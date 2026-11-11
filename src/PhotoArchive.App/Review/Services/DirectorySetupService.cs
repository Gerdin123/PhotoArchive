using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using PhotoArchive.App.Diagnostics;
using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;
using PhotoArchive.Infrastructure;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.App.Review;

public sealed class DirectorySetupService
{
    private static readonly TimeSpan DefaultExternalPreprocessorTimeout = TimeSpan.FromMinutes(30);
    private readonly IApplicationLogger logger;
    private readonly IVideoThumbnailService videoThumbnailService;
    private readonly TimeSpan externalPreprocessorTimeout;

    public DirectorySetupService(
        IApplicationLogger? logger = null,
        IVideoThumbnailService? videoThumbnailService = null,
        TimeSpan? externalPreprocessorTimeout = null)
    {
        this.logger = logger ?? AppLog.Current;
        this.videoThumbnailService = videoThumbnailService ?? new PlaceholderVideoThumbnailService();
        this.externalPreprocessorTimeout = externalPreprocessorTimeout ?? DefaultExternalPreprocessorTimeout;
    }

    public async Task<DirectorySetupResult> OpenOrPreprocessAsync(
        string inputRoot,
        string outputRoot,
        string databasePath,
        IProgress<DirectorySetupProgress>? progress = null,
        bool forceClean = false,
        PreprocessorEngine preprocessorEngine = PreprocessorEngine.CSharpInProcess,
        CancellationToken cancellationToken = default)
    {
        var progressStartedAtUtc = DateTimeOffset.UtcNow;
        var fullInputRoot = Path.GetFullPath(inputRoot);
        var fullOutputRoot = Path.GetFullPath(outputRoot);
        var fullDatabasePath = Path.GetFullPath(databasePath);

        if (!Directory.Exists(fullInputRoot))
        {
            logger.Warning(nameof(DirectorySetupService), $"Input folder does not exist: {fullInputRoot}");
            throw new DirectoryNotFoundException($"Input folder does not exist: {fullInputRoot}");
        }

        if (forceClean)
        {
            ValidateForceCleanPaths(fullInputRoot, fullOutputRoot, fullDatabasePath);
            SqliteConnection.ClearAllPools();
            progress?.Report(DirectorySetupProgress.Create(
                "Force clean",
                "Removing previous PhotoArchive output and database...",
                filesFound: 0,
                filesProcessed: 0,
                totalFiles: 1,
                progressStartedAtUtc));
            ForceClean(fullOutputRoot, fullDatabasePath);
            progress?.Report(DirectorySetupProgress.Create(
                "Force clean",
                "Previous PhotoArchive output and database removed.",
                filesFound: 0,
                filesProcessed: 1,
                totalFiles: 1,
                progressStartedAtUtc));
        }

        var databaseDirectory = Path.GetDirectoryName(fullDatabasePath);
        if (!string.IsNullOrWhiteSpace(databaseDirectory))
        {
            Directory.CreateDirectory(databaseDirectory);
        }

        logger.Info(nameof(DirectorySetupService), $"Opening input '{fullInputRoot}', output '{fullOutputRoot}', database '{fullDatabasePath}', forceClean={forceClean}, preprocessor={preprocessorEngine}.");
        var preprocessorRequest = new PreprocessorRunRequest(
            fullInputRoot,
            fullOutputRoot,
            fullDatabasePath,
            progress,
            progressStartedAtUtc,
            cancellationToken);
        var preprocessorRunner = new PreprocessorRunnerFactory(logger, videoThumbnailService, externalPreprocessorTimeout)
            .Create(preprocessorEngine);
        progress?.Report(DirectorySetupProgress.Create(
            "Preparing",
            "Opening database...",
            filesFound: 0,
            filesProcessed: 0,
            totalFiles: 1,
            progressStartedAtUtc));

        await using var existingDbContext = PhotoArchiveDbContextFactory.Create(fullDatabasePath);
        await existingDbContext.Database.MigrateAsync(cancellationToken);
        preprocessorRunner.ValidateAvailable(preprocessorRequest);
        var existingCount = await existingDbContext.ArchiveFiles.CountAsync(cancellationToken);
        progress?.Report(DirectorySetupProgress.Create(
            "Preparing",
            "Database opened.",
            filesFound: existingCount,
            filesProcessed: 1,
            totalFiles: 1,
            progressStartedAtUtc));
        if (existingCount > 0)
        {
            logger.Info(nameof(DirectorySetupService), $"Existing database opened with {existingCount} file(s).");
            progress?.Report(DirectorySetupProgress.Create(
                "Opened",
                "Existing database opened.",
                filesFound: existingCount,
                filesProcessed: existingCount,
                totalFiles: existingCount,
                progressStartedAtUtc));
            await GenerateThumbnailsAsync(
                existingDbContext,
                fullOutputRoot,
                progress,
                existingCount,
                existingCount,
                progressStartedAtUtc,
                cancellationToken);
            return await CreateResultAsync(
                existingDbContext,
                preprocessed: false,
                databasePath: fullDatabasePath,
                outputRoot: fullOutputRoot,
                message: "Existing processed database opened.",
                progressStartedAtUtc,
                cancellationToken);
        }

        await existingDbContext.DisposeAsync();
        var preprocessorResult = await preprocessorRunner.RunAsync(preprocessorRequest);
        await using var processedDbContext = PhotoArchiveDbContextFactory.Create(fullDatabasePath);
        await processedDbContext.Database.MigrateAsync(cancellationToken);
        var processedCount = await processedDbContext.ArchiveFiles.CountAsync(cancellationToken);
        logger.Info(nameof(DirectorySetupService), $"Directory preprocessed through {preprocessorRunner.DisplayName} with {processedCount} imported file(s).");
        progress?.Report(DirectorySetupProgress.Create(
            "Complete",
            $"Directory preprocessed through {preprocessorRunner.DisplayName}. {processedCount} file(s).",
            filesFound: processedCount,
            filesProcessed: 1,
            totalFiles: 1,
            progressStartedAtUtc));
        return await CreateResultAsync(
            processedDbContext,
            preprocessed: true,
            databasePath: preprocessorResult.DatabasePath,
            outputRoot: preprocessorResult.OutputRoot,
            message: preprocessorResult.Message,
            progressStartedAtUtc,
            cancellationToken);
    }

    private static async Task<DirectorySetupResult> CreateResultAsync(
        PhotoArchiveDbContext dbContext,
        bool preprocessed,
        string databasePath,
        string outputRoot,
        string message,
        DateTimeOffset progressStartedAtUtc,
        CancellationToken cancellationToken)
    {
        var fileCount = await dbContext.ArchiveFiles.CountAsync(cancellationToken);
        var images = await dbContext.ArchiveFiles.CountAsync(
            file => file.MediaKind == MediaKind.SupportedImage
                && file.Status != ArchiveFileStatus.Duplicate
                && file.Status != ArchiveFileStatus.Deleted,
            cancellationToken);
        var videos = await dbContext.ArchiveFiles.CountAsync(
            file => file.MediaKind == MediaKind.SupportedVideo
                && file.Status != ArchiveFileStatus.Duplicate
                && file.Status != ArchiveFileStatus.Deleted,
            cancellationToken);
        var duplicates = await dbContext.ArchiveFiles.CountAsync(
            file => file.MediaKind == MediaKind.Duplicate || file.Status == ArchiveFileStatus.Duplicate,
            cancellationToken);
        var unsupported = await dbContext.ArchiveFiles.CountAsync(
            file => file.MediaKind == MediaKind.Unsupported || file.MediaKind == MediaKind.Unknown,
            cancellationToken);
        var totalBytes = await dbContext.ArchiveFiles.SumAsync(file => file.FileSizeBytes, cancellationToken);

        return new DirectorySetupResult(
            Preprocessed: preprocessed,
            FileCount: fileCount,
            Images: images,
            Videos: videos,
            Duplicates: duplicates,
            UnsupportedFiles: unsupported,
            TotalBytes: totalBytes,
            Elapsed: DateTimeOffset.UtcNow - progressStartedAtUtc,
            DatabasePath: databasePath,
            OutputRoot: outputRoot,
            Message: message);
    }

    private async Task GenerateThumbnailsAsync(
        PhotoArchiveDbContext dbContext,
        string outputRoot,
        IProgress<DirectorySetupProgress>? progress,
        int filesFound,
        int filesProcessed,
        DateTimeOffset progressStartedAtUtc,
        CancellationToken cancellationToken)
    {
        var supportedFiles = await dbContext.ArchiveFiles
            .Where(file => (file.MediaKind == MediaKind.SupportedImage || file.MediaKind == MediaKind.SupportedVideo)
                && file.Status != ArchiveFileStatus.Duplicate
                && file.Status != ArchiveFileStatus.Deleted
                && file.CurrentPath != null)
            .OrderBy(file => file.OriginalPath)
            .ToListAsync(cancellationToken);
        var supportedFileIds = supportedFiles.Select(file => file.Id).ToArray();
        var metadataByFileId = await dbContext.PhotoMetadata
            .Where(metadata => supportedFileIds.Contains(metadata.ArchiveFileId))
            .ToDictionaryAsync(metadata => metadata.ArchiveFileId, cancellationToken);
        await BackfillCameraMetadataAsync(supportedFiles, metadataByFileId, dbContext, cancellationToken);
        var thumbnailService = new AvaloniaThumbnailService();
        var thumbnailRoot = Path.Combine(outputRoot, "Thumbnails");
        await ReuseExistingThumbnailsAsync(dbContext, supportedFiles, metadataByFileId, thumbnailRoot, thumbnailService, cancellationToken);
        var candidates = supportedFiles
            .Where(file => !HasExistingThumbnail(file, thumbnailRoot))
            .ToList();

        if (candidates.Count == 0)
        {
            return;
        }

        for (var index = 0; index < candidates.Count; index++)
        {
            var file = candidates[index];
            progress?.Report(DirectorySetupProgress.Create(
                "Thumbnails",
                $"Generated {index} of {candidates.Count} thumbnail(s).",
                filesFound,
                filesProcessed: index,
                totalFiles: candidates.Count,
                progressStartedAtUtc));

            var thumbnailPath = Path.Combine(thumbnailRoot, $"{file.Id:N}.jpg");
            try
            {
                logger.Info(nameof(DirectorySetupService), $"Generating thumbnail {index + 1} of {candidates.Count} for '{file.CurrentPath}'.");
                var analysis = file.MediaKind == MediaKind.SupportedVideo
                    ? await videoThumbnailService.CreateThumbnailWithAnalysisAsync(file.CurrentPath!, thumbnailPath, cancellationToken)
                    : await thumbnailService.CreateThumbnailWithAnalysisAsync(file.CurrentPath!, thumbnailPath, cancellationToken);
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
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.Warning(nameof(DirectorySetupService), $"Thumbnail generation failed for '{file.CurrentPath}': {ex.Message}");
                await RecordThumbnailFailureAsync(dbContext, file.Id, file.CurrentPath!, thumbnailPath, ex.Message, cancellationToken);
            }
        }

        progress?.Report(DirectorySetupProgress.Create(
            "Thumbnails",
            $"Processed thumbnail generation for {candidates.Count} supported media file(s).",
            filesFound,
            filesProcessed: candidates.Count,
            totalFiles: candidates.Count,
            progressStartedAtUtc));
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
            logger.Warning(nameof(DirectorySetupService), $"Could not persist thumbnail failure for '{sourcePath}': {ex.Message}");
        }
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
                // Keep the existing thumbnail and avoid regenerating source media solely for optional visual metadata.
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

    private void ForceClean(string outputRoot, string databasePath)
    {
        foreach (var managedDirectory in new[] { "Photos", "Duplicates", "Unsupported", "Manifests", "Thumbnails" })
        {
            var path = Path.Combine(outputRoot, managedDirectory);
            if (Directory.Exists(path))
            {
                logger.Warning(nameof(DirectorySetupService), $"Force-clean removing managed output directory '{path}'.");
                Directory.Delete(path, recursive: true);
            }
        }

        foreach (var path in new[] { databasePath, databasePath + "-wal", databasePath + "-shm" })
        {
            if (File.Exists(path))
            {
                logger.Warning(nameof(DirectorySetupService), $"Force-clean removing database file '{path}'.");
                File.Delete(path);
            }
        }
    }

    private static void ValidateForceCleanPaths(string inputRoot, string outputRoot, string databasePath)
    {
        if (PathsOverlap(inputRoot, outputRoot))
        {
            throw new InvalidOperationException("Force-clean requires the cleaned output folder and original input folder to be separate, non-overlapping folders.");
        }

        if (IsSameOrSubPathOf(databasePath, inputRoot))
        {
            throw new InvalidOperationException("Force-clean requires the SQLite database to be outside the original input folder.");
        }
    }

    private static bool PathsOverlap(string firstPath, string secondPath)
    {
        return IsSameOrSubPathOf(firstPath, secondPath) || IsSameOrSubPathOf(secondPath, firstPath);
    }

    private static bool IsSameOrSubPathOf(string candidatePath, string parentPath)
    {
        var candidate = EnsureTrailingSeparator(Path.GetFullPath(candidatePath));
        var parent = EnsureTrailingSeparator(Path.GetFullPath(parentPath));
        return candidate.StartsWith(parent, StringComparison.OrdinalIgnoreCase);
    }

    private static string EnsureTrailingSeparator(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        return trimmed + Path.DirectorySeparatorChar;
    }
}
