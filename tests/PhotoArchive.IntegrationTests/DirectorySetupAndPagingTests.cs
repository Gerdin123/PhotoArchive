using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Diagnostics;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure;
using PhotoArchive.Infrastructure.Manifest;
using PhotoArchive.Infrastructure.Persistence;
using PhotoArchive.Infrastructure.Thumbnails;
using SkiaSharp;

namespace PhotoArchive.IntegrationTests;

public sealed class DirectorySetupAndPagingTests
{
    [Fact]
    public void DirectorySetupDefaults_places_cleaned_folder_next_to_input_and_database_inside_cleaned_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-defaults-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "folder");

        var defaults = DirectorySetupDefaults.FromInputRoot(input);

        Assert.Equal(Path.GetFullPath(input), defaults.InputRoot);
        Assert.Equal(Path.GetFullPath(input) + "cleaned", defaults.OutputRoot);
        Assert.Equal(Path.Combine(Path.GetFullPath(input) + "cleaned", "photoarchive.db"), defaults.DatabasePath);
    }

    [Fact]
    public void DirectorySetupSettingsStore_persists_paths_and_recovers_corrupt_primary_from_backup()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-settings-{Guid.NewGuid():N}");
        var settingsPath = Path.Combine(root, "settings.json");

        try
        {
            var store = new DirectorySetupSettingsStore(settingsPath);
            var settings = new DirectorySetupSettings(
                InputRoot: Path.Combine(root, "input"),
                OutputRoot: Path.Combine(root, "output"),
                DatabasePath: Path.Combine(root, "output", "photoarchive.db"),
                PreprocessorEngine: PreprocessorEngine.CSharpCli);

            store.Save(settings);

            Assert.Equal(settings, store.Load());

            File.WriteAllText(settingsPath, "{not json");
            var fallback = store.Load();
            Assert.Equal(settings, fallback);
            Assert.Equal(SettingsRecoveryKind.Backup, store.Recovery!.Kind);

            File.WriteAllText(settingsPath + ".bak", "invalid backup");
            fallback = store.Load();
            Assert.Null(fallback.InputRoot);
            Assert.Null(fallback.OutputRoot);
            Assert.Null(fallback.DatabasePath);
            Assert.Equal(SettingsRecoveryKind.Defaults, store.Recovery!.Kind);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_can_preprocess_empty_database_through_csharp_cli()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-cli-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        var logDirectory = Path.Combine(root, "logs");
        var reports = new List<DirectorySetupProgress>();
        Directory.CreateDirectory(input);
        WriteTestImage(Path.Combine(input, "IMG_20100102.jpg"));
        await File.WriteAllBytesAsync(Path.Combine(input, "VID_20100102.mp4"), MinimalMp4Header());

        try
        {
            var result = await new DirectorySetupService(new FileApplicationLogger(logDirectory)).OpenOrPreprocessAsync(
                input,
                output,
                databasePath,
                new CapturingProgress(reports),
                preprocessorEngine: PreprocessorEngine.CSharpCli);

            Assert.True(result.Preprocessed);
            Assert.Equal(2, result.FileCount);
            Assert.Contains("C# CLI", result.Message);
            Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(output, "Manifests"), "preprocessing-*.json"));
            Assert.Contains(reports, report => report.Phase == "Preparing" && report.Percentage == 100d && report.EstimatedRemaining == TimeSpan.Zero);
            Assert.Contains(reports, report => report.Phase == "Scanning" && report.Percentage == 100d);
            Assert.Contains(reports, report => report.Phase == "Analyzing" && report.Percentage == 100d);
            Assert.Contains(reports, report => report.Phase == "Copying" && report.Percentage == 100d);
            Assert.Contains(reports, report => report.Phase == "Importing" && report.Percentage == 100d);
            Assert.Contains(reports, report => report.Phase == "Thumbnails" && report.Percentage == 100d && report.EstimatedRemaining == TimeSpan.Zero);

            await using var dbContext = PhotoArchiveDbContextFactory.Create(databasePath);
            var files = await dbContext.ArchiveFiles.OrderBy(file => file.OriginalFileName).ToListAsync();
            Assert.Equal(["IMG_20100102.jpg", "VID_20100102.mp4"], files.Select(file => file.OriginalFileName).ToArray());
            Assert.All(files, file =>
            {
                Assert.Equal(ArchiveFileStatus.Processed, file.Status);
                Assert.True(File.Exists(file.CurrentPath));
                Assert.Equal(ThumbnailStatus.Generated, file.ThumbnailStatus);
                Assert.NotNull(file.ThumbnailPath);
                Assert.True(File.Exists(file.ThumbnailPath));
            });
            Assert.Equal(2, await dbContext.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Generated"));
            var logText = string.Join(Environment.NewLine, Directory.EnumerateFiles(logDirectory, "*.log").Select(File.ReadAllText));
            Assert.Contains("Launching C# CLI preprocessor:", logText);
            Assert.Contains("--manifest", logText);
            Assert.DoesNotContain("--db", logText);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_csharp_cli_timeout_fails_visibly()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-cli-timeout-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "IMG_20100102.jpg"), new byte[] { 0xff, 0xd8, 0xff, 0x01 });

        try
        {
            var exception = await Assert.ThrowsAsync<TimeoutException>(() =>
                new DirectorySetupService(externalPreprocessorTimeout: TimeSpan.Zero)
                    .OpenOrPreprocessAsync(
                        input,
                        output,
                        databasePath,
                        preprocessorEngine: PreprocessorEngine.CSharpCli));

            Assert.Contains("C# CLI preprocessor did not finish", exception.Message);
            Assert.Contains("fail visibly", exception.Message);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_reuses_existing_database_with_rust_selected()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-rust-missing-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);

        try
        {
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.Add(new ArchiveFile
                {
                    OriginalPath = Path.Combine(input, "old.jpg"),
                    CurrentPath = Path.Combine(output, "Photos", "old.jpg"),
                    OriginalFileName = "old.jpg",
                    Extension = ".jpg",
                    FileSizeBytes = 1,
                    Sha256Hash = "old",
                    MediaKind = MediaKind.SupportedImage,
                    Status = ArchiveFileStatus.Processed
                });
                await dbContext.SaveChangesAsync();
            }

            var result = await new DirectorySetupService().OpenOrPreprocessAsync(
                input, output, databasePath, preprocessorEngine: PreprocessorEngine.RustCli);
            Assert.False(result.Preprocessed);
            Assert.Equal(1, result.FileCount);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_preprocesses_empty_database_and_reuses_existing_database()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "IMG_20100102.jpg"), new byte[] { 0xff, 0xd8, 0xff, 0x01 });

        try
        {
            var service = new DirectorySetupService();
            var first = await service.OpenOrPreprocessAsync(input, output, databasePath);
            var second = await service.OpenOrPreprocessAsync(input, output, databasePath);

            Assert.True(first.Preprocessed);
            Assert.False(second.Preprocessed);
            Assert.Equal(1, first.FileCount);
            Assert.Equal(1, second.FileCount);

            await using var dbContext = PhotoArchiveDbContextFactory.Create(databasePath);
            Assert.Equal(1, await dbContext.ArchiveFiles.CountAsync());
            var file = await dbContext.ArchiveFiles.SingleAsync();
            Assert.Equal(ThumbnailStatus.Failed, file.ThumbnailStatus);
            Assert.Null(file.ThumbnailPath);
            Assert.Equal(2, await dbContext.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Failed"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_persists_generated_thumbnails_and_visual_metadata()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-thumbnail-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        WriteTestImage(Path.Combine(input, "IMG_20100102.jpg"));

        try
        {
            var result = await new DirectorySetupService(videoThumbnailService: new FakeVideoThumbnailService())
                .OpenOrPreprocessAsync(input, output, databasePath);

            Assert.True(result.Preprocessed);
            await using var dbContext = PhotoArchiveDbContextFactory.Create(databasePath);
            var file = await dbContext.ArchiveFiles.SingleAsync();
            var metadata = await dbContext.PhotoMetadata.SingleAsync();
            Assert.Equal(ThumbnailStatus.Generated, file.ThumbnailStatus);
            Assert.NotNull(file.ThumbnailPath);
            Assert.True(File.Exists(file.ThumbnailPath));
            Assert.Matches("^#[0-9A-F]{6}$", metadata.AverageColorHex);
            Assert.Matches("^[0-9A-F]{16}$", metadata.PerceptualHash);
            Assert.Equal(1, await dbContext.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Generated"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task In_process_setup_preserves_approved_order_and_audits_mixed_thumbnail_results()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-parallel-setup-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var database = Path.Combine(root, "archive.db");
        var firstFolder = Directory.CreateDirectory(Path.Combine(input, "year", "month", "a")).FullName;
        var secondFolder = Directory.CreateDirectory(Path.Combine(input, "year", "month", "b")).FullName;
        var image = Path.Combine(firstFolder, "IMG_20100102.jpg");
        var duplicate = Path.Combine(secondFolder, "IMG_20100102.jpg");
        var corrupt = Path.Combine(secondFolder, "IMG_20100103.jpg");
        WriteTestImage(image);
        File.Copy(image, duplicate);
        await File.WriteAllBytesAsync(corrupt, [0xff, 0xd8, 0xff, 0x01]);
        try
        {
            IReadOnlyList<ManifestFileRecord>? approvedFiles = null;
            await new DirectorySetupService().OpenOrPreprocessAsync(input, output, database,
                approvePlan: (preview, _) =>
                {
                    approvedFiles = preview.Manifest.Files;
                    return Task.FromResult(true);
                });
            var manifestPath = Assert.Single(Directory.GetFiles(Path.Combine(output, "Manifests"), "*.json"),
                path => !path.EndsWith(".preview.json", StringComparison.OrdinalIgnoreCase));
            var manifest = await new PreprocessingManifestReader().ReadAsync(manifestPath);
            Assert.NotNull(approvedFiles);
            Assert.Equal(approvedFiles.Select(file => (file.SourcePath, file.PlannedDestination, file.CanonicalSourcePath, file.Sha256Hash)),
                manifest.Files.Select(file => (file.SourcePath, file.PlannedDestination, file.CanonicalSourcePath, file.Sha256Hash)));
            Assert.Single(manifest.Files, file => file.IsDuplicate);
            var hashService = new FileSystemHashService();
            foreach (var file in manifest.Files)
            {
                Assert.Equal("Copied", file.ExecutionResult);
                Assert.Equal(file.Sha256Hash, await hashService.ComputeSha256Async(file.SourcePath));
                Assert.Equal(file.Sha256Hash, await hashService.ComputeSha256Async(file.PlannedDestination));
            }

            var generated = Assert.Single(manifest.Files, file => file.ThumbnailStatus == ThumbnailStatus.Generated);
            Assert.True(File.Exists(generated.ThumbnailPath));
            Assert.Equal(ThumbnailStatus.Failed, Assert.Single(manifest.Files, file => file.SourcePath == corrupt).ThumbnailStatus);
            Assert.Single(Directory.GetFiles(Path.Combine(output, "Thumbnails")));
            await using var db = PhotoArchiveDbContextFactory.Create(database);
            var results = await db.OperationLogs.Where(log => log.OperationType == "Thumbnail")
                .OrderBy(log => log.Result).Select(log => log.Result).ToListAsync();
            Assert.Equal(new[] { "Failed", "Generated" }, results);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreprocessingThumbnailService_applies_exif_orientation_to_generated_thumbnail()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-thumbnail-orientation-{Guid.NewGuid():N}");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(root);
        var sourcePath = Path.Combine(FindRepositoryRoot(), "tests", "SampleImages", "20220910 - 1.jpg");

        try
        {
            var fileId = Guid.NewGuid();
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.Add(new ArchiveFile
                {
                    Id = fileId,
                    OriginalPath = sourcePath,
                    CurrentPath = sourcePath,
                    OriginalFileName = Path.GetFileName(sourcePath),
                    Extension = ".jpg",
                    FileSizeBytes = new FileInfo(sourcePath).Length,
                    Sha256Hash = "hash",
                    MediaKind = MediaKind.SupportedImage,
                    Status = ArchiveFileStatus.Processed
                });
                dbContext.PhotoMetadata.Add(new PhotoMetadata
                {
                    ArchiveFileId = fileId,
                    InferredTakenDate = new DateTimeOffset(2022, 9, 10, 0, 0, 0, TimeSpan.Zero),
                    DateConfidence = DateConfidence.High
                });
                await dbContext.SaveChangesAsync();

                await new PreprocessingThumbnailService().GenerateAsync(dbContext, output);
            }

            await using var verification = PhotoArchiveDbContextFactory.Create(databasePath);
            var file = await verification.ArchiveFiles.SingleAsync();
            Assert.Equal(ThumbnailStatus.Generated, file.ThumbnailStatus);
            Assert.NotNull(file.ThumbnailPath);
            using var thumbnail = SKBitmap.Decode(file.ThumbnailPath);
            Assert.NotNull(thumbnail);
            Assert.True(thumbnail.Height > thumbnail.Width);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task PreprocessingThumbnailService_generates_stable_video_poster_without_decoding_video()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-thumbnail-video-{Guid.NewGuid():N}");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        var videoPath = Path.Combine(output, "Photos", "2010-2019", "2010", "20100102 - 1.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(videoPath)!);
        await File.WriteAllBytesAsync(videoPath, MinimalMp4Header());

        try
        {
            var fileId = Guid.NewGuid();
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.Add(new ArchiveFile
                {
                    Id = fileId,
                    OriginalPath = Path.Combine(root, "input", "VID_20100102.mp4"),
                    CurrentPath = videoPath,
                    OriginalFileName = "VID_20100102.mp4",
                    Extension = ".mp4",
                    FileSizeBytes = new FileInfo(videoPath).Length,
                    Sha256Hash = "video-hash",
                    MediaKind = MediaKind.SupportedVideo,
                    Status = ArchiveFileStatus.Processed
                });
                dbContext.PhotoMetadata.Add(new PhotoMetadata
                {
                    ArchiveFileId = fileId,
                    InferredTakenDate = new DateTimeOffset(2010, 1, 2, 0, 0, 0, TimeSpan.Zero),
                    DateConfidence = DateConfidence.High
                });
                await dbContext.SaveChangesAsync();

                await new PreprocessingThumbnailService().GenerateAsync(dbContext, output);
            }

            await using var verification = PhotoArchiveDbContextFactory.Create(databasePath);
            var file = await verification.ArchiveFiles.SingleAsync();
            var metadata = await verification.PhotoMetadata.SingleAsync();
            Assert.Equal(ThumbnailStatus.Generated, file.ThumbnailStatus);
            Assert.NotNull(file.ThumbnailPath);
            Assert.True(File.Exists(file.ThumbnailPath));
            using var thumbnail = SKBitmap.Decode(file.ThumbnailPath);
            Assert.NotNull(thumbnail);
            Assert.Equal(480, thumbnail.Width);
            Assert.Equal(270, thumbnail.Height);
            Assert.Equal(480, metadata.Width);
            Assert.Equal(270, metadata.Height);
            Assert.Matches("^#[0-9A-F]{6}$", metadata.AverageColorHex);
            Assert.Matches("^[0-9A-F]{16}$", metadata.PerceptualHash);
            Assert.Equal(1, await verification.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Generated"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task PreprocessingThumbnailService_generates_video_poster_for_malformed_video_bytes()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-thumbnail-video-malformed-{Guid.NewGuid():N}");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        var videoPath = Path.Combine(output, "Photos", "2010-2019", "2010", "20100102 - 1.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(videoPath)!);
        await File.WriteAllBytesAsync(videoPath, [0x00, 0x01, 0x02, 0x03, 0xff, 0xfe]);

        try
        {
            var fileId = Guid.NewGuid();
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.Add(new ArchiveFile
                {
                    Id = fileId,
                    OriginalPath = Path.Combine(root, "input", "VID_20100102.mp4"),
                    CurrentPath = videoPath,
                    OriginalFileName = "VID_20100102.mp4",
                    Extension = ".mp4",
                    FileSizeBytes = new FileInfo(videoPath).Length,
                    Sha256Hash = "malformed-video-hash",
                    MediaKind = MediaKind.SupportedVideo,
                    Status = ArchiveFileStatus.Processed
                });
                dbContext.PhotoMetadata.Add(new PhotoMetadata
                {
                    ArchiveFileId = fileId,
                    InferredTakenDate = new DateTimeOffset(2010, 1, 2, 0, 0, 0, TimeSpan.Zero),
                    DateConfidence = DateConfidence.High
                });
                await dbContext.SaveChangesAsync();

                await new PreprocessingThumbnailService().GenerateAsync(dbContext, output);
            }

            await using var verification = PhotoArchiveDbContextFactory.Create(databasePath);
            var file = await verification.ArchiveFiles.SingleAsync();
            var metadata = await verification.PhotoMetadata.SingleAsync();
            Assert.Equal(ThumbnailStatus.Generated, file.ThumbnailStatus);
            Assert.NotNull(file.ThumbnailPath);
            Assert.True(File.Exists(file.ThumbnailPath));
            using var thumbnail = SKBitmap.Decode(file.ThumbnailPath);
            Assert.NotNull(thumbnail);
            Assert.Equal(480, thumbnail.Width);
            Assert.Equal(270, thumbnail.Height);
            Assert.Equal(480, metadata.Width);
            Assert.Equal(270, metadata.Height);
            Assert.Equal(1, await verification.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Generated"));
            Assert.Equal(0, await verification.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Failed"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task PreprocessingThumbnailService_records_missing_video_failure_and_continues()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-thumbnail-video-missing-{Guid.NewGuid():N}");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        var missingVideoPath = Path.Combine(output, "Photos", "2010-2019", "2010", "missing.mp4");
        var existingVideoPath = Path.Combine(output, "Photos", "2010-2019", "2010", "existing.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(existingVideoPath)!);
        await File.WriteAllBytesAsync(existingVideoPath, MinimalMp4Header());
        var progress = new List<ThumbnailGenerationProgress>();

        try
        {
            var missingId = Guid.NewGuid();
            var existingId = Guid.NewGuid();
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                AddThumbnailCandidate(dbContext, missingId, missingVideoPath, "missing.mp4", MediaKind.SupportedVideo);
                AddThumbnailCandidate(dbContext, existingId, existingVideoPath, "existing.mp4", MediaKind.SupportedVideo);
                await dbContext.SaveChangesAsync();

                await new PreprocessingThumbnailService().GenerateAsync(dbContext, output, progress.Add);
            }

            await using var verification = PhotoArchiveDbContextFactory.Create(databasePath);
            var missing = await verification.ArchiveFiles.SingleAsync(file => file.Id == missingId);
            var existing = await verification.ArchiveFiles.SingleAsync(file => file.Id == existingId);
            Assert.Equal(ThumbnailStatus.Failed, missing.ThumbnailStatus);
            Assert.Null(missing.ThumbnailPath);
            Assert.Equal(ThumbnailStatus.Generated, existing.ThumbnailStatus);
            Assert.NotNull(existing.ThumbnailPath);
            Assert.True(File.Exists(existing.ThumbnailPath));
            Assert.Equal(1, await verification.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Failed"));
            Assert.Equal(1, await verification.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Generated"));
            Assert.Equal(2, progress.Last().CompletedFiles);
            Assert.Equal(2, progress.Last().TotalFiles);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task PreprocessingThumbnailService_reuses_existing_deterministic_thumbnail()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-thumbnail-reuse-{Guid.NewGuid():N}");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        var sourcePath = Path.Combine(output, "Photos", "2010-2019", "2010", "20100102 - 1.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        WriteTestImage(sourcePath);

        try
        {
            var fileId = Guid.NewGuid();
            var existingThumbnailPath = Path.Combine(output, "Thumbnails", $"{fileId:N}.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(existingThumbnailPath)!);
            WriteTestImage(existingThumbnailPath);
            var existingThumbnailWriteTime = File.GetLastWriteTimeUtc(existingThumbnailPath);

            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                AddThumbnailCandidate(dbContext, fileId, sourcePath, "IMG_20100102.jpg", MediaKind.SupportedImage);
                await dbContext.SaveChangesAsync();

                await new PreprocessingThumbnailService().GenerateAsync(dbContext, output);
            }

            await using var verification = PhotoArchiveDbContextFactory.Create(databasePath);
            var file = await verification.ArchiveFiles.SingleAsync();
            var metadata = await verification.PhotoMetadata.SingleAsync();
            Assert.Equal(ThumbnailStatus.Generated, file.ThumbnailStatus);
            Assert.Equal(existingThumbnailPath, file.ThumbnailPath);
            Assert.Equal(existingThumbnailWriteTime, File.GetLastWriteTimeUtc(existingThumbnailPath));
            Assert.Matches("^#[0-9A-F]{6}$", metadata.AverageColorHex);
            Assert.Matches("^[0-9A-F]{16}$", metadata.PerceptualHash);
            Assert.Equal(0, await verification.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Generated"));
            Assert.Equal(0, await verification.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Failed"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task PhotoArchiveCli_execute_with_malformed_video_thumbnail_exits_zero_not_failed_operation_code()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-cli-video-thumbnail-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "VID_20100102.mp4"), [0x76, 0x69, 0x64, 0x65, 0x6f, 0x3f]);

        try
        {
            using var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "dotnet",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            // The project reference builds the CLI before this test. A nested `dotnet run`
            // can leave an MSBuild server holding redirected pipes open after the CLI exits.
            process.StartInfo.ArgumentList.Add(typeof(CliOptions).Assembly.Location);
            process.StartInfo.ArgumentList.Add("--input");
            process.StartInfo.ArgumentList.Add(input);
            process.StartInfo.ArgumentList.Add("--output");
            process.StartInfo.ArgumentList.Add(output);
            process.StartInfo.ArgumentList.Add("--db");
            process.StartInfo.ArgumentList.Add(databasePath);
            process.StartInfo.ArgumentList.Add("--execute");

            Assert.True(process.Start());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var standardOutputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var standardErrorTask = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
            var standardOutput = await standardOutputTask;
            var standardError = await standardErrorTask;

            Assert.NotEqual(3, process.ExitCode);
            Assert.True(process.ExitCode == 0, $"Expected CLI exit code 0. Actual {process.ExitCode}.{Environment.NewLine}STDOUT:{Environment.NewLine}{standardOutput}{Environment.NewLine}STDERR:{Environment.NewLine}{standardError}");
            Assert.DoesNotContain("Completed with", standardError, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("PROGRESS|Thumbnails|", standardOutput, StringComparison.Ordinal);

            await using var dbContext = PhotoArchiveDbContextFactory.Create(databasePath);
            var file = await dbContext.ArchiveFiles.SingleAsync();
            Assert.Equal(MediaKind.SupportedVideo, file.MediaKind);
            Assert.Equal(ThumbnailStatus.Generated, file.ThumbnailStatus);
            Assert.NotNull(file.ThumbnailPath);
            Assert.True(File.Exists(file.ThumbnailPath));
            Assert.Equal(1, await dbContext.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Generated"));
            Assert.Equal(0, await dbContext.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Failed"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_regenerates_missing_thumbnails_when_opening_existing_database()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-thumbnail-open-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        var currentPath = Path.Combine(output, "Photos", "2010-2019", "2010", "20100102 - 1.jpg");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(Path.GetDirectoryName(currentPath)!);
        WriteTestImage(currentPath);

        try
        {
            var fileId = Guid.NewGuid();
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.Add(new ArchiveFile
                {
                    Id = fileId,
                    OriginalPath = Path.Combine(input, "IMG_20100102.jpg"),
                    CurrentPath = currentPath,
                    OriginalFileName = "IMG_20100102.jpg",
                    Extension = ".jpg",
                    FileSizeBytes = new FileInfo(currentPath).Length,
                    Sha256Hash = "hash",
                    MediaKind = MediaKind.SupportedImage,
                    Status = ArchiveFileStatus.Processed,
                    ThumbnailStatus = ThumbnailStatus.Failed
                });
                dbContext.PhotoMetadata.Add(new PhotoMetadata
                {
                    ArchiveFileId = fileId,
                    InferredTakenDate = new DateTimeOffset(2010, 1, 2, 0, 0, 0, TimeSpan.Zero),
                    DateConfidence = DateConfidence.High
                });
                await dbContext.SaveChangesAsync();
            }

            var result = await new DirectorySetupService().OpenOrPreprocessAsync(input, output, databasePath);

            Assert.False(result.Preprocessed);
            await using var verification = PhotoArchiveDbContextFactory.Create(databasePath);
            var file = await verification.ArchiveFiles.SingleAsync();
            var metadata = await verification.PhotoMetadata.SingleAsync();
            Assert.Equal(ThumbnailStatus.Generated, file.ThumbnailStatus);
            Assert.True(File.Exists(file.ThumbnailPath));
            Assert.Matches("^#[0-9A-F]{6}$", metadata.AverageColorHex);
            Assert.Matches("^[0-9A-F]{16}$", metadata.PerceptualHash);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_reuses_existing_thumbnails_when_opening_existing_database()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-thumbnail-reuse-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        var currentPath = Path.Combine(output, "Photos", "2010-2019", "2010", "20100102 - 1.jpg");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(Path.GetDirectoryName(currentPath)!);
        WriteTestImage(currentPath);

        try
        {
            var fileId = Guid.NewGuid();
            var existingThumbnailPath = Path.Combine(output, "Thumbnails", $"{fileId:N}.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(existingThumbnailPath)!);
            WriteTestImage(existingThumbnailPath);
            var existingThumbnailWriteTime = File.GetLastWriteTimeUtc(existingThumbnailPath);

            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.Add(new ArchiveFile
                {
                    Id = fileId,
                    OriginalPath = Path.Combine(input, "IMG_20100102.jpg"),
                    CurrentPath = currentPath,
                    OriginalFileName = "IMG_20100102.jpg",
                    Extension = ".jpg",
                    FileSizeBytes = new FileInfo(currentPath).Length,
                    Sha256Hash = "hash",
                    MediaKind = MediaKind.SupportedImage,
                    Status = ArchiveFileStatus.Processed,
                    ThumbnailStatus = ThumbnailStatus.NotCreated
                });
                dbContext.PhotoMetadata.Add(new PhotoMetadata
                {
                    ArchiveFileId = fileId,
                    InferredTakenDate = new DateTimeOffset(2010, 1, 2, 0, 0, 0, TimeSpan.Zero),
                    DateConfidence = DateConfidence.High
                });
                await dbContext.SaveChangesAsync();
            }

            var result = await new DirectorySetupService().OpenOrPreprocessAsync(input, output, databasePath);

            Assert.False(result.Preprocessed);
            await using var verification = PhotoArchiveDbContextFactory.Create(databasePath);
            var file = await verification.ArchiveFiles.SingleAsync();
            var metadata = await verification.PhotoMetadata.SingleAsync();
            Assert.Equal(ThumbnailStatus.Generated, file.ThumbnailStatus);
            Assert.Equal(existingThumbnailPath, file.ThumbnailPath);
            Assert.Equal(existingThumbnailWriteTime, File.GetLastWriteTimeUtc(existingThumbnailPath));
            Assert.Matches("^#[0-9A-F]{6}$", metadata.AverageColorHex);
            Assert.Matches("^[0-9A-F]{16}$", metadata.PerceptualHash);
            Assert.Equal(0, await verification.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Generated"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_backfills_camera_metadata_when_opening_existing_database()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-camera-open-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        var currentPath = Path.Combine(output, "Photos", "2010-2019", "2010", "20100102 - 1.jpg");
        var thumbnailPath = Path.Combine(output, "Thumbnails", "existing.jpg");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(Path.GetDirectoryName(currentPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(thumbnailPath)!);
        WriteTestImageWithExif(currentPath, "Canon", "EOS R6");
        await File.WriteAllBytesAsync(thumbnailPath, [0xFF, 0xD8, 0xFF, 0xD9]);

        try
        {
            var fileId = Guid.NewGuid();
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.Add(new ArchiveFile
                {
                    Id = fileId,
                    OriginalPath = Path.Combine(input, "IMG_20100102.jpg"),
                    CurrentPath = currentPath,
                    OriginalFileName = "IMG_20100102.jpg",
                    Extension = ".jpg",
                    FileSizeBytes = new FileInfo(currentPath).Length,
                    Sha256Hash = "hash",
                    MediaKind = MediaKind.SupportedImage,
                    Status = ArchiveFileStatus.Processed,
                    ThumbnailPath = thumbnailPath,
                    ThumbnailStatus = ThumbnailStatus.Generated
                });
                dbContext.PhotoMetadata.Add(new PhotoMetadata
                {
                    ArchiveFileId = fileId,
                    InferredTakenDate = new DateTimeOffset(2010, 1, 2, 0, 0, 0, TimeSpan.Zero),
                    DateConfidence = DateConfidence.High,
                    AverageColorHex = "#FF0000",
                    PerceptualHash = "FFFFFFFFFFFFFFFF",
                    Width = 640,
                    Height = 480
                });
                await dbContext.SaveChangesAsync();
            }

            var result = await new DirectorySetupService().OpenOrPreprocessAsync(input, output, databasePath);

            Assert.False(result.Preprocessed);
            await using var verification = PhotoArchiveDbContextFactory.Create(databasePath);
            var metadata = await verification.PhotoMetadata.SingleAsync();
            Assert.Equal("Canon", metadata.CameraMake);
            Assert.Equal("EOS R6", metadata.CameraModel);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_force_clean_reprocesses_existing_database_and_removes_managed_output()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-force-clean-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(Path.Combine(output, "Photos"));
        Directory.CreateDirectory(Path.Combine(output, "Thumbnails"));
        Directory.CreateDirectory(Path.Combine(output, "KeepMe"));
        await File.WriteAllBytesAsync(Path.Combine(input, "IMG_20100102.jpg"), new byte[] { 0xff, 0xd8, 0xff, 0x01 });
        await File.WriteAllBytesAsync(Path.Combine(input, "THM_20100102.jpg"), new byte[] { 0xff, 0xd8, 0xff, 0x01 });
        await File.WriteAllTextAsync(Path.Combine(output, "Photos", "stale.txt"), "old run");
        await File.WriteAllTextAsync(Path.Combine(output, "Thumbnails", "stale.jpg"), "old thumbnail");
        await File.WriteAllTextAsync(Path.Combine(output, "KeepMe", "notes.txt"), "not managed by PhotoArchive");

        try
        {
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.Add(new ArchiveFile
                {
                    OriginalPath = Path.Combine(input, "old.jpg"),
                    CurrentPath = Path.Combine(output, "Photos", "old.jpg"),
                    OriginalFileName = "old.jpg",
                    Extension = ".jpg",
                    FileSizeBytes = 1,
                    Sha256Hash = "old",
                    MediaKind = MediaKind.SupportedImage,
                    Status = ArchiveFileStatus.Processed
                });
                await dbContext.SaveChangesAsync();
            }

            SqliteConnection.ClearAllPools();
            var result = await new DirectorySetupService().OpenOrPreprocessAsync(
                input,
                output,
                databasePath,
                forceClean: true);

            Assert.True(result.Preprocessed);
            Assert.Equal(1, result.FileCount);
            Assert.False(File.Exists(Path.Combine(output, "Photos", "stale.txt")));
            Assert.False(File.Exists(Path.Combine(output, "Thumbnails", "stale.jpg")));
            Assert.True(File.Exists(Path.Combine(output, "KeepMe", "notes.txt")));

            await using var verification = PhotoArchiveDbContextFactory.Create(databasePath);
            var names = await verification.ArchiveFiles.Select(file => file.OriginalFileName).ToListAsync();
            Assert.Equal(["IMG_20100102.jpg"], names);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_force_clean_can_remove_database_after_existing_archive_was_opened()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-force-clean-open-db-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "IMG_20100102.jpg"), new byte[] { 0xff, 0xd8, 0xff, 0x01 });

        try
        {
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.Add(new ArchiveFile
                {
                    OriginalPath = Path.Combine(input, "old.jpg"),
                    CurrentPath = Path.Combine(output, "Photos", "old.jpg"),
                    OriginalFileName = "old.jpg",
                    Extension = ".jpg",
                    FileSizeBytes = 1,
                    Sha256Hash = "old",
                    MediaKind = MediaKind.SupportedImage,
                    Status = ArchiveFileStatus.Processed
                });
                await dbContext.SaveChangesAsync();
            }

            var service = new DirectorySetupService();
            var opened = await service.OpenOrPreprocessAsync(input, output, databasePath);
            var cleaned = await service.OpenOrPreprocessAsync(input, output, databasePath, forceClean: true);

            Assert.False(opened.Preprocessed);
            Assert.True(cleaned.Preprocessed);
            await using var verification = PhotoArchiveDbContextFactory.Create(databasePath);
            Assert.Equal(["IMG_20100102.jpg"], await verification.ArchiveFiles
                .Select(file => file.OriginalFileName)
                .ToListAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_force_clean_rejects_output_or_database_inside_input()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-force-clean-invalid-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        Directory.CreateDirectory(input);

        try
        {
            var service = new DirectorySetupService();
            var outputInsideInput = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.OpenOrPreprocessAsync(
                    input,
                    Path.Combine(input, "cleaned"),
                    Path.Combine(root, "photoarchive.db"),
                    forceClean: true));
            var databaseInsideInput = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.OpenOrPreprocessAsync(
                    input,
                    Path.Combine(root, "output"),
                    Path.Combine(input, "photoarchive.db"),
                    forceClean: true));
            var sameFolder = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.OpenOrPreprocessAsync(
                    input,
                    input,
                    Path.Combine(root, "photoarchive.db"),
                    forceClean: true));

            Assert.Contains("non-overlapping", outputInsideInput.Message);
            Assert.Contains("SQLite database", databaseInsideInput.Message);
            Assert.Contains("non-overlapping", sameFolder.Message);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_force_clean_rejects_output_parent_of_input_without_deleting_input()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-force-clean-parent-{Guid.NewGuid():N}");
        var output = root;
        var input = Path.Combine(root, "Photos");
        var originalFile = Path.Combine(input, "original.jpg");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        await File.WriteAllTextAsync(originalFile, "original");

        try
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new DirectorySetupService().OpenOrPreprocessAsync(
                    input,
                    output,
                    databasePath,
                    forceClean: true));

            Assert.Contains("non-overlapping", exception.Message);
            Assert.True(File.Exists(originalFile));
            Assert.False(File.Exists(databasePath));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_creates_database_parent_folder_for_default_cleaned_database()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-db-folder-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "folder");
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "IMG_20100102.jpg"), new byte[] { 0xff, 0xd8, 0xff, 0x01 });
        var defaults = DirectorySetupDefaults.FromInputRoot(input);

        try
        {
            var result = await new DirectorySetupService().OpenOrPreprocessAsync(
                defaults.InputRoot,
                defaults.OutputRoot,
                defaults.DatabasePath);

            Assert.True(result.Preprocessed);
            Assert.True(File.Exists(defaults.DatabasePath));
            Assert.StartsWith(defaults.OutputRoot, defaults.DatabasePath, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_reports_progress_for_preprocessing_phases()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-progress-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "IMG_20100102.jpg"), new byte[] { 0xff, 0xd8, 0xff, 0x01 });
        await File.WriteAllTextAsync(Path.Combine(input, "notes.txt"), "unsupported");
        var reports = new List<DirectorySetupProgress>();

        try
        {
            var result = await new DirectorySetupService(new FileApplicationLogger(Path.Combine(root, "logs")))
                .OpenOrPreprocessAsync(input, output, databasePath, new CapturingProgress(reports));

            Assert.True(result.Preprocessed);
            Assert.Equal(1, result.ImagesLeft);
            Assert.Equal(1, result.Images);
            Assert.Equal(0, result.Videos);
            Assert.Equal(0, result.Duplicates);
            Assert.Equal(1, result.UnsupportedFiles);
            Assert.Equal(
                new FileInfo(Path.Combine(input, "IMG_20100102.jpg")).Length + new FileInfo(Path.Combine(input, "notes.txt")).Length,
                result.TotalBytes);
            Assert.True(result.Elapsed >= TimeSpan.Zero);
            Assert.Contains(reports, report => report.Phase == "Preparing" && report.Percentage == 100d);
            Assert.Contains(reports, report => report.Phase == "Scanning" && report.FilesFound == 2 && report.Percentage == 100d && report.TotalBytes == result.TotalBytes);
            Assert.Contains(reports, report => report.Phase == "Analyzing" && report.FilesProcessed == 2 && report.Percentage == 100d);
            Assert.Contains(reports, report => report.Phase == "Writing manifest" && report.Percentage == 100d);
            Assert.Contains(reports, report => report.Phase == "Copying" && report.TotalFiles == 2);
            Assert.Contains(reports, report => report.Phase == "Writing final manifest" && report.Percentage == 100d);
            Assert.Contains(reports, report => report.Phase == "Importing" && report.Percentage == 100d);
            Assert.True(
                reports.FindIndex(report => report.Phase == "Thumbnails")
                < reports.FindIndex(report => report.Phase == "Writing final manifest"));
            var complete = Assert.Single(reports, report => report.Phase == "Complete");
            Assert.Equal(2, complete.FilesFound);
            Assert.Equal(1, complete.FilesProcessed);
            Assert.Equal(100d, complete.Percentage);
            Assert.Equal(TimeSpan.Zero, complete.EstimatedRemaining);
            Assert.True(complete.Elapsed >= TimeSpan.Zero);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_skips_thumbnail_and_system_artifacts()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-skip-thumbs-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "IMG_20100102.jpg"), new byte[] { 0xff, 0xd8, 0xff, 0x01 });
        await File.WriteAllTextAsync(Path.Combine(input, "Thumbs.db"), "windows thumbnail cache");
        await File.WriteAllTextAsync(Path.Combine(input, "movie.THM"), "camera thumbnail sidecar");
        await File.WriteAllBytesAsync(Path.Combine(input, "thumb.jpg"), new byte[] { 0xff, 0xd8, 0xff, 0x01 });
        await File.WriteAllBytesAsync(Path.Combine(input, "THM_2812.jpg"), new byte[] { 0xff, 0xd8, 0xff, 0x01 });
        var thumbnailJpeg = Path.Combine(input, "IMG_2812THM.JPG");
        await File.WriteAllTextAsync(thumbnailJpeg, "thumbnail fixture");
        var reports = new List<DirectorySetupProgress>();

        try
        {
            var result = await new DirectorySetupService(new FileApplicationLogger(Path.Combine(root, "logs")))
                .OpenOrPreprocessAsync(input, output, databasePath, new CapturingProgress(reports));

            Assert.Equal(1, result.FileCount);
            await using var dbContext = PhotoArchiveDbContextFactory.Create(databasePath);
            var files = await dbContext.ArchiveFiles
                .OrderBy(file => file.OriginalFileName)
                .Select(file => file.OriginalFileName)
                .ToListAsync();
            Assert.Equal(["IMG_20100102.jpg"], files);
            Assert.Equal("thumbnail fixture", await File.ReadAllTextAsync(thumbnailJpeg));
            var scanning = Assert.Single(reports, report => report.Phase == "Scanning");
            Assert.Equal(6, scanning.FilesFound);
            Assert.Equal(6, scanning.TotalFiles);
            Assert.Equal(100d, scanning.Percentage);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_imports_mp4_as_supported_video_and_skips_thumbnail_generation()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-video-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        var videoPath = Path.Combine(input, "VID_20100102.mp4");
        await File.WriteAllBytesAsync(videoPath, MinimalMp4Header());

        try
        {
            var result = await new DirectorySetupService(videoThumbnailService: new FakeVideoThumbnailService())
                .OpenOrPreprocessAsync(input, output, databasePath);

            Assert.True(result.Preprocessed);
            Assert.Equal(1, result.FileCount);
            Assert.Equal(1, result.ImagesLeft);
            Assert.Equal(0, result.UnsupportedFiles);

            await using var dbContext = PhotoArchiveDbContextFactory.Create(databasePath);
            var file = await dbContext.ArchiveFiles.SingleAsync();
            Assert.Equal(MediaKind.SupportedVideo, file.MediaKind);
            Assert.Equal(ThumbnailStatus.Generated, file.ThumbnailStatus);
            Assert.NotNull(file.ThumbnailPath);
            Assert.True(File.Exists(file.ThumbnailPath));
            Assert.EndsWith(Path.Combine("Photos", "2010-2019", "2010", "20100102 - 1.mp4"), file.CurrentPath);
            Assert.True(File.Exists(file.CurrentPath));
            Assert.Equal(1, await dbContext.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Generated"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_generates_stable_video_poster_without_decoding_video()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-video-placeholder-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "VID_20100102.mp4"), MinimalMp4Header());

        try
        {
            await new DirectorySetupService().OpenOrPreprocessAsync(input, output, databasePath);

            await using var dbContext = PhotoArchiveDbContextFactory.Create(databasePath);
            var file = await dbContext.ArchiveFiles.SingleAsync();
            var metadata = await dbContext.PhotoMetadata.SingleAsync();
            Assert.Equal(MediaKind.SupportedVideo, file.MediaKind);
            Assert.Equal(ThumbnailStatus.Generated, file.ThumbnailStatus);
            Assert.NotNull(file.ThumbnailPath);
            Assert.True(File.Exists(file.ThumbnailPath));
            Assert.NotNull(metadata.AverageColorHex);
            Assert.NotNull(metadata.PerceptualHash);
            Assert.Equal(1, await dbContext.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Generated"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_records_video_thumbnail_failure_without_aborting_setup()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-video-thumbnail-fail-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "VID_20100102.mp4"), MinimalMp4Header());

        try
        {
            var result = await new DirectorySetupService(videoThumbnailService: new ThrowingVideoThumbnailService())
                .OpenOrPreprocessAsync(input, output, databasePath);

            Assert.True(result.Preprocessed);
            Assert.Equal(1, result.FileCount);
            await using var dbContext = PhotoArchiveDbContextFactory.Create(databasePath);
            var file = await dbContext.ArchiveFiles.SingleAsync();
            Assert.Equal(MediaKind.SupportedVideo, file.MediaKind);
            Assert.Equal(ThumbnailStatus.Failed, file.ThumbnailStatus);
            Assert.Null(file.ThumbnailPath);
            var failure = await dbContext.OperationLogs.SingleAsync(log => log.OperationType == "Thumbnail" && log.Result == "Failed");
            Assert.Contains("Synthetic video thumbnail failure", failure.ErrorMessage);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_imports_avi_as_supported_video_and_routes_technical_unsupported_files()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-avi-tech-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "VID_20100102.avi"), MinimalAviHeader());
        await File.WriteAllTextAsync(Path.Combine(input, "camera_20100102.info"), "camera index");
        await File.WriteAllTextAsync(Path.Combine(input, "imageiio.pe4"), "camera sidecar");

        try
        {
            var result = await new DirectorySetupService(videoThumbnailService: new FakeVideoThumbnailService())
                .OpenOrPreprocessAsync(input, output, databasePath);

            Assert.True(result.Preprocessed);
            Assert.Equal(3, result.FileCount);
            Assert.Equal(1, result.ImagesLeft);
            Assert.Equal(2, result.UnsupportedFiles);

            await using var dbContext = PhotoArchiveDbContextFactory.Create(databasePath);
            var video = await dbContext.ArchiveFiles.SingleAsync(file => file.Extension == ".avi");
            var info = await dbContext.ArchiveFiles.SingleAsync(file => file.Extension == ".info");
            var pe4 = await dbContext.ArchiveFiles.SingleAsync(file => file.Extension == ".pe4");

            Assert.Equal(MediaKind.SupportedVideo, video.MediaKind);
            Assert.Equal(ThumbnailStatus.Generated, video.ThumbnailStatus);
            Assert.NotNull(video.ThumbnailPath);
            Assert.True(File.Exists(video.ThumbnailPath));
            Assert.EndsWith(Path.Combine("Photos", "2010-2019", "2010", "20100102 - 1.avi"), video.CurrentPath);
            Assert.EndsWith(Path.Combine("Unsupported", "TechnicalMetadata", "2010-2019", "2010", "camera_20100102.info"), info.CurrentPath);
            Assert.Contains($"{Path.DirectorySeparatorChar}Unsupported{Path.DirectorySeparatorChar}TechnicalMetadata{Path.DirectorySeparatorChar}", pe4.CurrentPath);
            Assert.EndsWith("imageiio.pe4", pe4.CurrentPath);
            Assert.True(File.Exists(video.CurrentPath));
            Assert.True(File.Exists(info.CurrentPath));
            Assert.True(File.Exists(pe4.CurrentPath));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void FileApplicationLogger_writes_structured_daily_log_file()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-logs-{Guid.NewGuid():N}");

        try
        {
            var logger = new FileApplicationLogger(root);
            logger.Info("TestSource", "Started");
            logger.Warning("TestSource", "Careful");
            logger.Error("TestSource", "Failed", new InvalidOperationException("Boom"));

            var logPath = Assert.Single(Directory.EnumerateFiles(root, "photoarchive-*.log"));
            var text = File.ReadAllText(logPath);
            Assert.Contains(" INF TestSource Started", text);
            Assert.Contains(" WRN TestSource Careful", text);
            Assert.Contains(" ERR TestSource Failed", text);
            Assert.Contains("InvalidOperationException", text);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_rejects_missing_input_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-missing-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "missing");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(root);

        try
        {
            var exception = await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
                new DirectorySetupService().OpenOrPreprocessAsync(input, output, databasePath));

            Assert.Contains(Path.GetFullPath(input), exception.Message);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DirectorySetupService_rejects_cleaned_output_inside_original_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-invalid-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(input, "cleaned");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "IMG_20100102.jpg"), new byte[] { 0xff, 0xd8, 0xff, 0x01 });

        try
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new DirectorySetupService().OpenOrPreprocessAsync(input, output, databasePath));

            Assert.Contains("Output path cannot be inside input path", exception.Message);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Review_repository_returns_paged_sorted_home_results_and_needs_review_filter()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-page-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(root);

        try
        {
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                for (var i = 0; i < 30; i++)
                {
                    var id = Guid.NewGuid();
                    dbContext.ArchiveFiles.Add(new ArchiveFile
                    {
                        Id = id,
                        OriginalPath = Path.Combine(root, $"photo-{i:00}.jpg"),
                        CurrentPath = Path.Combine(root, $"archive-photo-{i:00}.jpg"),
                        OriginalFileName = $"photo-{i:00}.jpg",
                        Extension = ".jpg",
                        FileSizeBytes = 1,
                        Sha256Hash = $"hash-{i:00}",
                        MediaKind = MediaKind.SupportedImage,
                        Status = i % 10 == 0 ? ArchiveFileStatus.NeedsReview : ArchiveFileStatus.Processed
                    });
                    dbContext.PhotoMetadata.Add(new PhotoMetadata
                    {
                        ArchiveFileId = id,
                        InferredTakenDate = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero).AddDays(i),
                        DateConfidence = i % 10 == 0 ? DateConfidence.Unknown : DateConfidence.High
                    });
                }

                await dbContext.SaveChangesAsync();
            }

            var repository = new PhotoReviewRepository(databasePath);
            var pageTwo = await repository.GetPhotoPageAsync(new ReviewFilter(SortMode: ReviewSortMode.DateDescending), pageNumber: 2, pageSize: 10);
            var needsReview = await repository.GetPhotoPageAsync(new ReviewFilter(UncertainOrUnprocessedOnly: true), pageNumber: 1, pageSize: 20);

            Assert.Equal(30, pageTwo.TotalCount);
            Assert.Equal(2, pageTwo.PageNumber);
            Assert.Equal(10, pageTwo.Photos.Count);
            Assert.Equal("photo-19.jpg", pageTwo.Photos[0].OriginalFileName);
            Assert.Equal(3, needsReview.TotalCount);
            Assert.All(needsReview.Photos, photo => Assert.True(photo.Status == ArchiveFileStatus.NeedsReview || photo.DateConfidence == DateConfidence.Unknown));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Review_repository_counts_and_pages_beyond_five_thousand_rows()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-page-large-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(root);

        try
        {
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                for (var i = 0; i < 5015; i++)
                {
                    var id = Guid.NewGuid();
                    dbContext.ArchiveFiles.Add(new ArchiveFile
                    {
                        Id = id,
                        OriginalPath = Path.Combine(root, $"photo-{i:0000}.jpg"),
                        CurrentPath = Path.Combine(root, $"archive-photo-{i:0000}.jpg"),
                        OriginalFileName = $"photo-{i:0000}.jpg",
                        Extension = ".jpg",
                        FileSizeBytes = 1,
                        Sha256Hash = $"hash-{i:0000}",
                        MediaKind = MediaKind.SupportedImage,
                        Status = ArchiveFileStatus.Processed
                    });
                    dbContext.PhotoMetadata.Add(new PhotoMetadata
                    {
                        ArchiveFileId = id,
                        InferredTakenDate = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(i),
                        DateConfidence = DateConfidence.High
                    });
                }

                await dbContext.SaveChangesAsync();
            }

            var page = await new PhotoReviewRepository(databasePath).GetPhotoPageAsync(
                new ReviewFilter(SortMode: ReviewSortMode.DateAscending),
                pageNumber: 251,
                pageSize: 20);

            Assert.Equal(5015, page.TotalCount);
            Assert.Equal(251, page.PageNumber);
            Assert.Equal(251, page.TotalPages);
            Assert.Equal(15, page.Photos.Count);
            Assert.Equal("photo-5000.jpg", page.Photos[0].OriginalFileName);
            Assert.Equal(5015, page.Summary.ArchiveFiles);
            Assert.Equal(5015, page.Summary.SupportedImages);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private sealed class CapturingProgress : IProgress<DirectorySetupProgress>
    {
        private readonly List<DirectorySetupProgress> reports;

        public CapturingProgress(List<DirectorySetupProgress> reports)
        {
            this.reports = reports;
        }

        public void Report(DirectorySetupProgress value)
        {
            reports.Add(value);
        }
    }

    private sealed class FakeVideoThumbnailService : IVideoThumbnailService
    {
        public Task<ThumbnailAnalysis> CreateThumbnailWithAnalysisAsync(
            string sourcePath,
            string outputPath,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            WriteTestImage(outputPath);
            return Task.FromResult(new ThumbnailAnalysis(outputPath, "#FF0000", "FFFFFFFFFFFFFFFF", 640, 360));
        }
    }

    private sealed class ThrowingVideoThumbnailService : IVideoThumbnailService
    {
        public Task<ThumbnailAnalysis> CreateThumbnailWithAnalysisAsync(
            string sourcePath,
            string outputPath,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new NotSupportedException("Synthetic video thumbnail failure.");
        }
    }

    private static void AddThumbnailCandidate(
        PhotoArchiveDbContext dbContext,
        Guid fileId,
        string currentPath,
        string fileName,
        MediaKind mediaKind)
    {
        dbContext.ArchiveFiles.Add(new ArchiveFile
        {
            Id = fileId,
            OriginalPath = currentPath,
            CurrentPath = currentPath,
            OriginalFileName = fileName,
            Extension = Path.GetExtension(fileName),
            FileSizeBytes = File.Exists(currentPath) ? new FileInfo(currentPath).Length : 0,
            Sha256Hash = fileId.ToString("N"),
            MediaKind = mediaKind,
            Status = ArchiveFileStatus.Processed,
            ThumbnailStatus = ThumbnailStatus.NotCreated
        });
        dbContext.PhotoMetadata.Add(new PhotoMetadata
        {
            ArchiveFileId = fileId,
            InferredTakenDate = new DateTimeOffset(2010, 1, 2, 0, 0, 0, TimeSpan.Zero),
            DateConfidence = DateConfidence.High
        });
    }

    private static void WriteTestImage(string path)
    {
        using var bitmap = new SKBitmap(8, 8);
        bitmap.Erase(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality: 90);
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }

    private static void WriteTestImageWithExif(string path, string make, string model)
    {
        static void AddUInt16(List<byte> bytes, ushort value)
        {
            bytes.Add((byte)(value & 0xFF));
            bytes.Add((byte)(value >> 8));
        }

        static void AddUInt32(List<byte> bytes, uint value)
        {
            bytes.Add((byte)(value & 0xFF));
            bytes.Add((byte)((value >> 8) & 0xFF));
            bytes.Add((byte)((value >> 16) & 0xFF));
            bytes.Add((byte)((value >> 24) & 0xFF));
        }

        static void AddAsciiEntry(List<byte> bytes, ushort tag, byte[] value, uint valueOffset)
        {
            AddUInt16(bytes, tag);
            AddUInt16(bytes, 2);
            AddUInt32(bytes, (uint)value.Length);
            AddUInt32(bytes, valueOffset);
        }

        var makeBytes = System.Text.Encoding.ASCII.GetBytes(make + '\0');
        var modelBytes = System.Text.Encoding.ASCII.GetBytes(model + '\0');
        const uint firstValueOffset = 38;
        var modelOffset = firstValueOffset + (uint)makeBytes.Length;
        var tiff = new List<byte>
        {
            (byte)'I',
            (byte)'I'
        };
        AddUInt16(tiff, 42);
        AddUInt32(tiff, 8);
        AddUInt16(tiff, 2);
        AddAsciiEntry(tiff, 0x010F, makeBytes, firstValueOffset);
        AddAsciiEntry(tiff, 0x0110, modelBytes, modelOffset);
        AddUInt32(tiff, 0);
        tiff.AddRange(makeBytes);
        tiff.AddRange(modelBytes);

        var payload = new List<byte>
        {
            (byte)'E',
            (byte)'x',
            (byte)'i',
            (byte)'f',
            0,
            0
        };
        payload.AddRange(tiff);
        var segmentLength = payload.Count + 2;
        var jpeg = new List<byte>
        {
            0xFF,
            0xD8,
            0xFF,
            0xE1,
            (byte)(segmentLength >> 8),
            (byte)(segmentLength & 0xFF)
        };
        jpeg.AddRange(payload);
        jpeg.Add(0xFF);
        jpeg.Add(0xD9);

        File.WriteAllBytes(path, jpeg.ToArray());
    }

    private static byte[] MinimalMp4Header()
    {
        return
        [
            0x00, 0x00, 0x00, 0x18,
            0x66, 0x74, 0x79, 0x70,
            0x69, 0x73, 0x6f, 0x6d,
            0x00, 0x00, 0x02, 0x00,
            0x69, 0x73, 0x6f, 0x6d,
            0x69, 0x73, 0x6f, 0x32
        ];
    }

    private static byte[] MinimalAviHeader()
    {
        return
        [
            0x52, 0x49, 0x46, 0x46,
            0x24, 0x08, 0x00, 0x00,
            0x41, 0x56, 0x49, 0x20
        ];
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PhotoArchive.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not locate PhotoArchive.slnx.");
    }
}
