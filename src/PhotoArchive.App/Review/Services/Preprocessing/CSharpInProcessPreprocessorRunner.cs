using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Diagnostics;
using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;
using PhotoArchive.Infrastructure;
using PhotoArchive.Infrastructure.Manifest;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.App.Review;

public sealed class CSharpInProcessPreprocessorRunner : IPreprocessorRunner
{
    private readonly IApplicationLogger logger;
    private readonly IVideoThumbnailService videoThumbnailService;

    public CSharpInProcessPreprocessorRunner(
        IApplicationLogger logger,
        IVideoThumbnailService videoThumbnailService)
    {
        this.logger = logger;
        this.videoThumbnailService = videoThumbnailService;
    }

    public PreprocessorEngine Engine => PreprocessorEngine.CSharpInProcess;

    public string DisplayName => "C# in-process preprocessor";

    public void ValidateAvailable(PreprocessorRunRequest request)
    {
    }

    public async Task<PreprocessorRunResult> RunAsync(PreprocessorRunRequest request)
    {
        using var installedOperation = InstalledOperationGate.Current.AcquireWork();
        ApplicationStoragePaths.RequireOutsideInstallation(request.OutputRoot);
        ApplicationStoragePaths.RequireOutsideInstallation(request.DatabasePath);
        if (File.Exists(request.DatabasePath)) await new DatabaseUpgradeService().EnsureReadyAsync(request.DatabasePath, request.CancellationToken);
        var scanner = new FileSystemScanner();
        var classifier = new SimpleFileClassifier();
        var hashService = new FileSystemHashService();
        var metadataReader = new ExifToolMetadataReader(new FileSystemMetadataReader());
        var dateInference = new DateInferenceService();
        var timer = Stopwatch.StartNew();
        var (files, filesFound, totalBytes) = await Task.Run(async () =>
        {
            var candidates = new List<ScannedFile>();
            var found = 0;
            long bytes = 0;
            await foreach (var file in scanner.ScanAsync(request.InputRoot, request.CancellationToken))
            {
                found++;
                if (!PreprocessingFileFilter.ShouldSkip(file))
                {
                    candidates.Add(file);
                    bytes += file.FileSizeBytes;
                }
            }

            return (candidates, found, bytes);
        }, request.CancellationToken).ConfigureAwait(false);
        LogDuration("Scanning", timer);
        var totalFiles = files.Count;
        var skippedFiles = filesFound - totalFiles;
        logger.Info(nameof(CSharpInProcessPreprocessorRunner), $"Found {filesFound} file(s), skipping {skippedFiles} thumbnail/system artifact(s), preprocessing {totalFiles} file(s).");
        Report(request, "Scanning", totalFiles == 0 ? $"No processable files found. Skipped {skippedFiles} thumbnail/system artifact(s)." : $"Found {totalFiles} processable file(s). Skipped {skippedFiles}.", filesFound, filesFound, filesFound, totalBytes);

        using var analysisResources = new PreprocessingResources();
        using var metadataSlots = new SemaphoreSlim(Math.Clamp(analysisResources.ProcessorLimit, 1, 4));
        var analyzedFiles = new AnalyzedFile[totalFiles];
        for (var start = 0; start < totalFiles;)
        {
            var workers = analysisResources.Workers();
            var count = Math.Min(Math.Max(32, workers * 2), totalFiles - start);
            await Parallel.ForEachAsync(
                Enumerable.Range(start, count),
                new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = request.CancellationToken },
                async (index, token) =>
                {
                    var file = files[index];
                    var classification = await classifier.ClassifyAsync(file, token);
                    var hash = await hashService.ComputeSha256Async(file.FullPath, token);
                    await metadataSlots.WaitAsync(token);
                    DateInferenceEvidence evidence;
                    try
                    {
                        evidence = await metadataReader.ReadDateEvidenceAsync(file, token);
                    }
                    finally
                    {
                        metadataSlots.Release();
                    }

                    analyzedFiles[index] = new AnalyzedFile(file, classification.MediaKind, hash, evidence, dateInference.Infer(evidence));
                });
            start += count;
            Report(request, "Analyzing", $"Analyzed {start} of {totalFiles}: {files[start - 1].OriginalFileName}", filesFound, start, totalFiles, totalBytes);
        }
        LogDuration("Analyzing", timer);

        Report(request, "Planning", "Building deterministic output plan...", filesFound, 0, 1, totalBytes);
        var settings = new PreprocessingSettings(
            InputRoot: request.InputRoot,
            OutputRoot: request.OutputRoot,
            Execute: request.Execute);
        var plan = new OutputPlanner().CreatePlan(new PreprocessingRun(settings, DateTimeOffset.UtcNow, analyzedFiles));
        if (request.ApprovedManifestPath is not null)
        {
            await PreprocessingPlanApproval.ValidateAsync(request.ApprovedManifestPath, plan, request.CancellationToken);
        }

        var validationErrors = new OutputPlanValidator().Validate(plan, request.PreviewReplacingOutput);
        if (validationErrors.Count > 0)
        {
            logger.Warning(nameof(CSharpInProcessPreprocessorRunner), $"Plan validation failed with {validationErrors.Count} error(s).");
            throw new InvalidOperationException(string.Join(Environment.NewLine, validationErrors));
        }

        Report(request, "Planning", "Output plan validated.", filesFound, 1, 1, totalBytes);
        Report(request, "Writing manifest", "Writing pre-copy manifest and operation log...", filesFound, 0, 1, totalBytes);
        await new PreprocessingManifestWriter().WriteAsync(plan, request.CancellationToken, request.ManifestPath);
        await new OperationLogWriter().WriteAsync(plan, request.CancellationToken);
        Report(request, "Writing manifest", "Pre-copy manifest and operation log written.", filesFound, 1, 1, totalBytes);
        LogDuration("Planning and writing preview", timer);
        if (!request.Execute)
        {
            return new PreprocessorRunResult(request.DatabasePath, request.OutputRoot, 0, "Dry-run plan created.");
        }

        Report(request, "Copying", "Copying and verifying files...", filesFound, 0, plan.Operations.Count, totalBytes);
        var copyWorkers = Math.Min(2, analysisResources.Workers());
        logger.Info(nameof(CSharpInProcessPreprocessorRunner), $"Copying with {copyWorkers} worker(s).");
        var executedOperations = await new ArchiveExecutor(hashService).ExecuteValidatedPlanAsync(
            plan,
            copyWorkers,
            operationProgress => Report(
                request,
                "Copying",
                $"Copied and verified {operationProgress.CompletedOperations} of {operationProgress.TotalOperations} file(s).",
                filesFound,
                operationProgress.CompletedOperations,
                operationProgress.TotalOperations,
                totalBytes),
            request.CancellationToken);
        plan = plan with
        {
            Operations = executedOperations,
            ExecutionCompleted = executedOperations.All(operation => operation.ExecutionResult != "Planned")
        };
        var executedManifestPath = await new PreprocessingManifestWriter().WriteAsync(plan, CancellationToken.None, request.ManifestPath);
        await new OperationLogWriter().WriteAsync(plan, CancellationToken.None);
        LogDuration("Copying and verifying", timer);
        request.CancellationToken.ThrowIfCancellationRequested();

        var failedCount = plan.Operations.Count(operation => operation.ExecutionResult == "Failed");
        if (failedCount > 0)
        {
            throw new InvalidOperationException($"Completed with {failedCount} failed operation(s). See '{executedManifestPath}'.");
        }

        await using var dbContext = PhotoArchiveDbContextFactory.Create(request.DatabasePath);
        await new DatabaseUpgradeService().EnsureReadyAsync(request.DatabasePath, request.CancellationToken);
        Report(request, "Importing", "Importing preprocessing results into database...", filesFound, 0, 1, totalBytes);
        await new PreprocessingPlanImporter().ImportAsync(dbContext, plan, request.CancellationToken);
        dbContext.ChangeTracker.Clear();
        Report(request, "Importing", "Preprocessing results imported into database.", filesFound, 1, 1, totalBytes);
        LogDuration("Importing", timer);

        try
        {
            await GenerateThumbnailsAsync(dbContext, request, filesFound, totalBytes);
        }
        catch (OperationCanceledException) when (request.CancellationToken.IsCancellationRequested)
        {
            await new PreprocessingManifestWriter().WriteAsync(plan, dbContext, CancellationToken.None, request.ManifestPath);
            throw;
        }
        finally
        {
            LogDuration("Thumbnails", timer);
        }

        Report(request, "Writing final manifest", "Writing post-thumbnail manifest and operation log...", filesFound, 0, 1, totalBytes);
        await new PreprocessingManifestWriter().WriteAsync(plan, dbContext, CancellationToken.None, request.ManifestPath);
        Report(request, "Writing final manifest", "Post-thumbnail manifest and operation log written.", filesFound, 1, 1, totalBytes);
        request.CancellationToken.ThrowIfCancellationRequested();

        logger.Info(nameof(CSharpInProcessPreprocessorRunner), $"Directory preprocessed with {analyzedFiles.Length} file(s).");
        return new PreprocessorRunResult(
            request.DatabasePath,
            request.OutputRoot,
            analyzedFiles.Length,
            $"Directory preprocessed with {DisplayName}. {analyzedFiles.Length} file(s). Skipped {skippedFiles} thumbnail/system artifact(s).");
    }

    private async Task GenerateThumbnailsAsync(
        PhotoArchiveDbContext dbContext,
        PreprocessorRunRequest request,
        int filesFound,
        long totalBytes)
    {
        var supportedFiles = await dbContext.ArchiveFiles
            .Where(file => (file.MediaKind == MediaKind.SupportedImage || file.MediaKind == MediaKind.SupportedVideo)
                && file.Status != ArchiveFileStatus.Duplicate
                && file.Status != ArchiveFileStatus.Deleted
                && file.CurrentPath != null)
            .OrderBy(file => file.OriginalPath)
            .ToListAsync(request.CancellationToken);
        var supportedFileIds = supportedFiles.Select(file => file.Id).ToArray();
        var metadataByFileId = await dbContext.PhotoMetadata
            .Where(metadata => supportedFileIds.Contains(metadata.ArchiveFileId))
            .ToDictionaryAsync(metadata => metadata.ArchiveFileId, request.CancellationToken);
        await BackfillCameraMetadataAsync(supportedFiles, metadataByFileId, dbContext, request.CancellationToken);
        var thumbnailService = new AvaloniaThumbnailService();
        var thumbnailRoot = Path.Combine(request.OutputRoot, "Thumbnails");
        await ReuseExistingThumbnailsAsync(dbContext, supportedFiles, metadataByFileId, thumbnailRoot, thumbnailService, request.CancellationToken);
        var candidates = supportedFiles
            .Where(file => !HasExistingThumbnail(file, thumbnailRoot))
            .ToList();
        var supportedFilesById = candidates.ToDictionary(file => file.Id);
        // Only track entities modified in the current batch. DetectChanges should not sweep the
        // entire imported archive once for every handful of thumbnails.
        dbContext.ChangeTracker.Clear();

        using var resources = new PreprocessingResources();
        var initialBudget = resources.MemoryBudget;
        logger.Info(nameof(CSharpInProcessPreprocessorRunner), $"Thumbnail memory budget: {initialBudget / (1024 * 1024)} MiB, up to {resources.ProcessorLimit} worker(s).");
        long? pendingEstimate = null;
        for (var next = 0; next < candidates.Count;)
        {
            request.CancellationToken.ThrowIfCancellationRequested();
            Report(request, "Thumbnails", $"Generated {next} of {candidates.Count} thumbnail(s).", filesFound, next, candidates.Count, totalBytes);
            var workerLimit = resources.Workers();
            var remainingBudget = resources.MemoryBudget;
            var jobs = new List<ThumbnailJob>();
            var results = new List<ThumbnailResult>();
            while (next < candidates.Count && jobs.Count < workerLimit)
            {
                var file = candidates[next];
                var path = Path.Combine(thumbnailRoot, $"{file.Id:N}.jpg");
                var job = new ThumbnailJob(file.Id, file.CurrentPath!, path, file.MediaKind == MediaKind.SupportedVideo);
                var estimate = pendingEstimate ?? (job.IsVideo ? 8 * 1024 * 1024 : AvaloniaThumbnailService.EstimateDecodeMemory(job.SourcePath));
                if (estimate > initialBudget)
                {
                    if (jobs.Count > 0) break;
                    results.Add(new ThumbnailResult(job, null, "Estimated image decode exceeds the available thumbnail memory budget."));
                    next++;
                    pendingEstimate = null;
                    break;
                }

                if (estimate > remainingBudget)
                {
                    pendingEstimate = estimate;
                    break;
                }

                jobs.Add(job);
                remainingBudget -= estimate;
                pendingEstimate = null;
                next++;
            }

            if (jobs.Count == 0 && results.Count == 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), request.CancellationToken);
                continue;
            }

            var generated = new ThumbnailResult[jobs.Count];
            // Finish and audit the current bounded batch before honoring cancellation.
            await Parallel.ForEachAsync(
                Enumerable.Range(0, jobs.Count),
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, jobs.Count) },
                async (index, _) => generated[index] = await GenerateThumbnailAsync(jobs[index], thumbnailService));

            foreach (var result in results.Concat(generated))
            {
                var file = supportedFilesById[result.Job.FileId];
                dbContext.Attach(file);
                file.ThumbnailPath = result.Analysis?.ThumbnailPath;
                file.ThumbnailStatus = result.Analysis is null ? ThumbnailStatus.Failed : ThumbnailStatus.Generated;
                if (result.Analysis is { } analysis && metadataByFileId.TryGetValue(file.Id, out var metadata))
                {
                    dbContext.Attach(metadata);
                    metadata.AverageColorHex = analysis.AverageColorHex;
                    metadata.PerceptualHash = analysis.PerceptualHash;
                    metadata.Width ??= analysis.Width;
                    metadata.Height ??= analysis.Height;
                }

                dbContext.OperationLogs.Add(new OperationLog
                {
                    OperationType = "Thumbnail",
                    SourcePath = result.Job.SourcePath,
                    DestinationPath = result.Job.DestinationPath,
                    Result = result.Analysis is null ? "Failed" : "Generated",
                    ErrorMessage = result.Error
                });
            }

            await dbContext.SaveChangesAsync(CancellationToken.None);
            dbContext.ChangeTracker.Clear();
        }

        request.CancellationToken.ThrowIfCancellationRequested();
        Report(request, "Thumbnails", $"Processed thumbnail generation for {candidates.Count} supported media file(s).", filesFound, candidates.Count, candidates.Count, totalBytes);
    }

    private async Task<ThumbnailResult> GenerateThumbnailAsync(ThumbnailJob job, AvaloniaThumbnailService thumbnailService)
    {
        var temporaryPath = Path.Combine(Path.GetDirectoryName(job.DestinationPath)!, $"thumbnail-{Guid.NewGuid():N}.tmp.jpg");
        try
        {
            var analysis = job.IsVideo
                ? await videoThumbnailService.CreateThumbnailWithAnalysisAsync(job.SourcePath, temporaryPath)
                : await thumbnailService.CreateThumbnailWithAnalysisAsync(job.SourcePath, temporaryPath);
            File.Move(temporaryPath, job.DestinationPath, overwrite: false);
            return new ThumbnailResult(job, analysis with { ThumbnailPath = job.DestinationPath }, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.Warning(nameof(CSharpInProcessPreprocessorRunner), $"Thumbnail generation failed for '{job.SourcePath}': {ex.Message}");
            return new ThumbnailResult(job, null, ex.Message);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.Warning(nameof(CSharpInProcessPreprocessorRunner), $"Could not remove temporary thumbnail '{temporaryPath}': {ex.Message}");
            }
        }
    }

    private sealed record ThumbnailJob(Guid FileId, string SourcePath, string DestinationPath, bool IsVideo);

    private sealed record ThumbnailResult(ThumbnailJob Job, ThumbnailAnalysis? Analysis, string? Error);

    private static async Task ReuseExistingThumbnailsAsync(
        PhotoArchiveDbContext dbContext,
        IReadOnlyList<ArchiveFile> supportedFiles,
        IReadOnlyDictionary<Guid, PhotoMetadata> metadataByFileId,
        string thumbnailRoot,
        AvaloniaThumbnailService thumbnailService,
        CancellationToken cancellationToken)
    {
        var changed = false;

        foreach (var file in supportedFiles)
        {
            var thumbnailPath = ResolveExistingThumbnailPath(file, thumbnailRoot);
            if (thumbnailPath is null)
            {
                continue;
            }

            if (file.ThumbnailStatus != ThumbnailStatus.Generated || file.ThumbnailPath != thumbnailPath)
            {
                file.ThumbnailPath = thumbnailPath;
                file.ThumbnailStatus = ThumbnailStatus.Generated;
                dbContext.OperationLogs.Add(new OperationLog
                {
                    OperationType = "Thumbnail",
                    SourcePath = file.CurrentPath!,
                    DestinationPath = thumbnailPath,
                    Result = "Reused"
                });
                changed = true;
            }

            if (!metadataByFileId.TryGetValue(file.Id, out var metadata) || HasVisualMetadata(metadata))
            {
                continue;
            }

            try
            {
                var analysis = await thumbnailService.AnalyzeExistingImageAsync(thumbnailPath, cancellationToken);
                metadata.AverageColorHex = analysis.AverageColorHex;
                metadata.PerceptualHash = analysis.PerceptualHash;
                metadata.Width ??= analysis.Width;
                metadata.Height ??= analysis.Height;
                changed = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _ = ex;
                // Existing thumbnails are enough to avoid regenerating source media.
            }
        }

        if (changed)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private static bool HasExistingThumbnail(ArchiveFile file, string thumbnailRoot)
    {
        return ResolveExistingThumbnailPath(file, thumbnailRoot) is not null;
    }

    private static string? ResolveExistingThumbnailPath(ArchiveFile file, string thumbnailRoot)
    {
        if (!string.IsNullOrWhiteSpace(file.ThumbnailPath) && File.Exists(file.ThumbnailPath))
        {
            return file.ThumbnailPath;
        }

        var deterministicPath = Path.Combine(thumbnailRoot, $"{file.Id:N}.jpg");
        return File.Exists(deterministicPath) ? deterministicPath : null;
    }

    private static bool HasVisualMetadata(PhotoMetadata metadata)
    {
        return !string.IsNullOrWhiteSpace(metadata.AverageColorHex)
            && !string.IsNullOrWhiteSpace(metadata.PerceptualHash)
            && metadata.Width is not null
            && metadata.Height is not null;
    }

    private static async Task BackfillCameraMetadataAsync(
        IReadOnlyList<ArchiveFile> supportedFiles,
        IReadOnlyDictionary<Guid, PhotoMetadata> metadataByFileId,
        PhotoArchiveDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var metadataReader = new FileSystemMetadataReader();
        var changed = false;

        foreach (var file in supportedFiles)
        {
            if (file.MediaKind != MediaKind.SupportedImage
                || string.IsNullOrWhiteSpace(file.CurrentPath)
                || !File.Exists(file.CurrentPath)
                || !metadataByFileId.TryGetValue(file.Id, out var metadata)
                || (!string.IsNullOrWhiteSpace(metadata.CameraMake) && !string.IsNullOrWhiteSpace(metadata.CameraModel)))
            {
                continue;
            }

            var evidence = await metadataReader.ReadDateEvidenceAsync(
                new ScannedFile(
                    file.CurrentPath,
                    file.OriginalFileName,
                    file.Extension,
                    file.FileSizeBytes),
                cancellationToken);

            if (string.IsNullOrWhiteSpace(metadata.CameraMake) && !string.IsNullOrWhiteSpace(evidence.CameraMake))
            {
                metadata.CameraMake = evidence.CameraMake;
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(metadata.CameraModel) && !string.IsNullOrWhiteSpace(evidence.CameraModel))
            {
                metadata.CameraModel = evidence.CameraModel;
                changed = true;
            }
        }

        if (changed)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private static void Report(
        PreprocessorRunRequest request,
        string phase,
        string message,
        int filesFound,
        int filesProcessed,
        int? totalFiles,
        long? totalBytes = null)
    {
        request.Progress?.Report(DirectorySetupProgress.Create(
            phase,
            message,
            filesFound,
            filesProcessed,
            totalFiles,
            request.ProgressStartedAtUtc,
            totalBytes));
    }

    private void LogDuration(string phase, Stopwatch timer)
    {
        logger.Info(nameof(CSharpInProcessPreprocessorRunner), $"{phase} finished in {timer.Elapsed.TotalSeconds:F2} seconds.");
        timer.Restart();
    }
}
