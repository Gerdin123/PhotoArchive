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
        var analyzedFiles = new List<AnalyzedFile>();
        var allFiles = Directory.EnumerateFiles(request.InputRoot, "*", SearchOption.AllDirectories)
            .Select(path => new
            {
                Path = path,
                FileName = Path.GetFileName(path),
                Extension = Path.GetExtension(path),
                Length = new FileInfo(path).Length
            })
            .ToList();
        var totalFiles = allFiles.Count(file => !PreprocessingFileFilter.ShouldSkip(file.FileName, file.Extension));
        var totalBytes = allFiles
            .Where(file => !PreprocessingFileFilter.ShouldSkip(file.FileName, file.Extension))
            .Sum(file => file.Length);
        var skippedFiles = allFiles.Count - totalFiles;
        logger.Info(nameof(CSharpInProcessPreprocessorRunner), $"Found {allFiles.Count} file(s), skipping {skippedFiles} thumbnail/system artifact(s), preprocessing {totalFiles} file(s).");
        Report(request, "Scanning", totalFiles == 0 ? $"No processable files found. Skipped {skippedFiles} thumbnail/system artifact(s)." : $"Found {totalFiles} processable file(s). Skipped {skippedFiles}.", allFiles.Count, allFiles.Count, allFiles.Count, totalBytes);

        await foreach (var scannedFile in scanner.ScanAsync(request.InputRoot, request.CancellationToken))
        {
            if (PreprocessingFileFilter.ShouldSkip(scannedFile))
            {
                logger.Info(nameof(CSharpInProcessPreprocessorRunner), $"Skipping thumbnail/system artifact '{scannedFile.FullPath}'.");
                continue;
            }

            var classification = await classifier.ClassifyAsync(scannedFile, request.CancellationToken);
            var hash = await hashService.ComputeSha256Async(scannedFile.FullPath, request.CancellationToken);
            var evidence = await metadataReader.ReadDateEvidenceAsync(scannedFile, request.CancellationToken);
            var inferredDate = dateInference.Infer(evidence);
            analyzedFiles.Add(new AnalyzedFile(scannedFile, classification.MediaKind, hash, evidence, inferredDate));
            Report(request, "Analyzing", $"Analyzed {analyzedFiles.Count} of {totalFiles}: {scannedFile.OriginalFileName}", allFiles.Count, analyzedFiles.Count, totalFiles, totalBytes);
        }

        Report(request, "Planning", "Building deterministic output plan...", allFiles.Count, 0, 1, totalBytes);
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

        Report(request, "Planning", "Output plan validated.", allFiles.Count, 1, 1, totalBytes);
        Report(request, "Writing manifest", "Writing pre-copy manifest and operation log...", allFiles.Count, 0, 1, totalBytes);
        await new PreprocessingManifestWriter().WriteAsync(plan, request.CancellationToken, request.ManifestPath);
        await new OperationLogWriter().WriteAsync(plan, request.CancellationToken);
        Report(request, "Writing manifest", "Pre-copy manifest and operation log written.", allFiles.Count, 1, 1, totalBytes);
        if (!request.Execute)
        {
            return new PreprocessorRunResult(request.DatabasePath, request.OutputRoot, 0, "Dry-run plan created.");
        }

        Report(request, "Copying", "Copying and verifying files...", allFiles.Count, 0, plan.Operations.Count, totalBytes);
        var executedOperations = await new ArchiveExecutor(hashService).ExecuteAsync(
            plan,
            operationProgress => Report(
                request,
                "Copying",
                $"Copied and verified {operationProgress.CompletedOperations} of {operationProgress.TotalOperations} file(s).",
                allFiles.Count,
                operationProgress.CompletedOperations,
                operationProgress.TotalOperations,
                totalBytes),
            request.CancellationToken);
        plan = plan with { Operations = executedOperations, ExecutionCompleted = true };
        var executedManifestPath = await new PreprocessingManifestWriter().WriteAsync(plan, request.CancellationToken, request.ManifestPath);
        await new OperationLogWriter().WriteAsync(plan, request.CancellationToken);

        var failedCount = plan.Operations.Count(operation => operation.ExecutionResult == "Failed");
        if (failedCount > 0)
        {
            throw new InvalidOperationException($"Completed with {failedCount} failed operation(s). See '{executedManifestPath}'.");
        }

        await using var dbContext = PhotoArchiveDbContextFactory.Create(request.DatabasePath);
        await new DatabaseUpgradeService().EnsureReadyAsync(request.DatabasePath, request.CancellationToken);
        Report(request, "Importing", "Importing preprocessing results into database...", allFiles.Count, 0, 1, totalBytes);
        await new PreprocessingPlanImporter().ImportAsync(dbContext, plan, request.CancellationToken);
        Report(request, "Importing", "Preprocessing results imported into database.", allFiles.Count, 1, 1, totalBytes);

        await GenerateThumbnailsAsync(dbContext, request, allFiles.Count, totalFiles, totalBytes);

        Report(request, "Writing final manifest", "Writing post-thumbnail manifest and operation log...", allFiles.Count, 0, 1, totalBytes);
        await new PreprocessingManifestWriter().WriteAsync(plan, dbContext, request.CancellationToken, request.ManifestPath);
        Report(request, "Writing final manifest", "Post-thumbnail manifest and operation log written.", allFiles.Count, 1, 1, totalBytes);

        logger.Info(nameof(CSharpInProcessPreprocessorRunner), $"Directory preprocessed with {analyzedFiles.Count} file(s).");
        return new PreprocessorRunResult(
            request.DatabasePath,
            request.OutputRoot,
            analyzedFiles.Count,
            $"Directory preprocessed with {DisplayName}. {analyzedFiles.Count} file(s). Skipped {skippedFiles} thumbnail/system artifact(s).");
    }

    private async Task GenerateThumbnailsAsync(
        PhotoArchiveDbContext dbContext,
        PreprocessorRunRequest request,
        int filesFound,
        int filesProcessed,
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

        for (var index = 0; index < candidates.Count; index++)
        {
            var file = candidates[index];
            Report(request, "Thumbnails", $"Generated {index} of {candidates.Count} thumbnail(s).", filesFound, index, candidates.Count, totalBytes);
            var thumbnailPath = Path.Combine(thumbnailRoot, $"{file.Id:N}.jpg");
            try
            {
                logger.Info(nameof(CSharpInProcessPreprocessorRunner), $"Generating thumbnail {index + 1} of {candidates.Count} for '{file.CurrentPath}'.");
                var analysis = file.MediaKind == MediaKind.SupportedVideo
                    ? await videoThumbnailService.CreateThumbnailWithAnalysisAsync(file.CurrentPath!, thumbnailPath, request.CancellationToken)
                    : await thumbnailService.CreateThumbnailWithAnalysisAsync(file.CurrentPath!, thumbnailPath, request.CancellationToken);
                file.ThumbnailPath = analysis.ThumbnailPath;
                file.ThumbnailStatus = ThumbnailStatus.Generated;
                if (metadataByFileId.TryGetValue(file.Id, out var metadata))
                {
                    metadata.AverageColorHex = analysis.AverageColorHex;
                    metadata.PerceptualHash = analysis.PerceptualHash;
                    metadata.Width ??= analysis.Width;
                    metadata.Height ??= analysis.Height;
                }

                dbContext.OperationLogs.Add(new OperationLog
                {
                    OperationType = "Thumbnail",
                    SourcePath = file.CurrentPath!,
                    DestinationPath = analysis.ThumbnailPath,
                    Result = "Generated"
                });
                await dbContext.SaveChangesAsync(request.CancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.Warning(nameof(CSharpInProcessPreprocessorRunner), $"Thumbnail generation failed for '{file.CurrentPath}': {ex.Message}");
                await RecordThumbnailFailureAsync(dbContext, file.Id, file.CurrentPath!, thumbnailPath, ex.Message, request.CancellationToken);
            }
        }

        Report(request, "Thumbnails", $"Processed thumbnail generation for {candidates.Count} supported media file(s).", filesFound, candidates.Count, candidates.Count, totalBytes);
    }

    private async Task RecordThumbnailFailureAsync(
        PhotoArchiveDbContext dbContext,
        Guid fileId,
        string sourcePath,
        string thumbnailPath,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        try
        {
            dbContext.ChangeTracker.Clear();
            var file = await dbContext.ArchiveFiles.SingleAsync(file => file.Id == fileId, cancellationToken);
            file.ThumbnailPath = null;
            file.ThumbnailStatus = ThumbnailStatus.Failed;
            dbContext.OperationLogs.Add(new OperationLog
            {
                OperationType = "Thumbnail",
                SourcePath = sourcePath,
                DestinationPath = thumbnailPath,
                Result = "Failed",
                ErrorMessage = errorMessage
            });
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.Warning(nameof(CSharpInProcessPreprocessorRunner), $"Could not persist thumbnail failure for '{sourcePath}': {ex.Message}");
        }
    }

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
}
