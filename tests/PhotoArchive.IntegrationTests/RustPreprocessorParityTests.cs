using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure;
using PhotoArchive.Infrastructure.Manifest;
using PhotoArchive.Infrastructure.Persistence;
using SkiaSharp;

namespace PhotoArchive.IntegrationTests;

public sealed class RustPreprocessorParityTests
{
    [RustReleaseFact]
    public async Task Rust_generates_HEIC_HEIF_and_large_image_thumbnails_and_records_corrupt_media_without_touching_originals()
    {
        var root = Path.Combine(FindRepositoryRoot(), "obj", $"photoarchive-rust-codecs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            foreach (var sample in new[] { ("small.heic", "inspection-red.heic", 32, 24),
                         ("small.heif", "inspection-red.heic", 32, 24), ("large.heic", "inspection-large.heic", 8000, 4000),
                         ("corrupt.heic", "", 0, 0) })
            {
                var input = Path.Combine(root, sample.Item1, "original med mellanslag 日本語");
                var output = Path.Combine(root, sample.Item1, "output");
                var database = Path.Combine(root, sample.Item1, "review.db");
                Directory.CreateDirectory(input);
                var source = Path.Combine(input, sample.Item1);
                if (sample.Item2.Length > 0) File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", sample.Item2), source);
                else await File.WriteAllTextAsync(source, "corrupt HEIC fixture");
                var hash = await new FileSystemHashService().ComputeSha256Async(source);
                await new DirectorySetupService().OpenOrPreprocessAsync(input, output, database,
                    preprocessorEngine: PreprocessorEngine.RustCli, approvePlan: (_, _) => Task.FromResult(true));
                var manifest = await ReadManifestAsync(output);
                var file = Assert.Single(manifest.Files);
                Assert.Equal("Copied", file.ExecutionResult);
                Assert.Equal(hash, await new FileSystemHashService().ComputeSha256Async(source));
                Assert.Equal(hash, await new FileSystemHashService().ComputeSha256Async(file.PlannedDestination));
                await using var context = PhotoArchiveDbContextFactory.Create(database);
                var imported = await context.ArchiveFiles.SingleAsync();
                if (sample.Item2.Length == 0)
                {
                    Assert.Equal(ThumbnailStatus.Failed, imported.ThumbnailStatus);
                    Assert.Null(file.ThumbnailPath);
                    Assert.False(string.IsNullOrWhiteSpace(file.ThumbnailError));
                    Assert.Contains("bounded decoder", file.ThumbnailError);
                    Assert.True(await context.OperationLogs.AnyAsync(log => log.OperationType == "Thumbnail" && log.Result == "Failed"));
                }
                else
                {
                    Assert.Equal(ThumbnailStatus.Generated, imported.ThumbnailStatus);
                    Assert.Equal(file.ThumbnailPath, imported.ThumbnailPath);
                    Assert.Null(file.ThumbnailError);
                    using var thumbnail = SKBitmap.Decode(file.ThumbnailPath);
                    Assert.NotNull(thumbnail);
                    Assert.InRange(thumbnail.Width, 1, 480);
                    Assert.InRange(thumbnail.Height, 1, 480);
                    Assert.Equal(sample.Item3 / (double)sample.Item4, thumbnail.Width / (double)thumbnail.Height, 2);
                    var pixel = thumbnail.GetPixel(thumbnail.Width / 2, thumbnail.Height / 2);
                    Assert.InRange(pixel.Red, 220, 255);
                    Assert.InRange(pixel.Blue, 0, 35);
                    Assert.NotNull(file.AverageColorHex);
                    Assert.Equal(16, file.PerceptualHash!.Length);
                    Assert.True(await context.OperationLogs.AnyAsync(log => log.OperationType == "Thumbnail" && log.Result == "Generated"));
                }
            }
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [RustReleaseFact]
    public async Task Rust_setup_imports_the_same_plan_as_csharp_and_records_thumbnail_results()
    {
        var root = Path.Combine(FindRepositoryRoot(), "obj", $"photoarchive-parity-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input with spaces");
        var csharpOutput = Path.Combine(root, "csharp");
        var rustOutput = Path.Combine(root, "rust");
        var database = Path.Combine(root, "review.db");
        Directory.CreateDirectory(input);
        try
        {
            using (var bitmap = new SKBitmap(32, 24))
            {
                bitmap.Erase(SKColors.CornflowerBlue);
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                await File.WriteAllBytesAsync(Path.Combine(input, "20070414-image.png"), data.ToArray());
            }

            var duplicates = Path.Combine(input, "longer duplicate folder");
            Directory.CreateDirectory(duplicates);
            File.Copy(Path.Combine(input, "20070414-image.png"), Path.Combine(duplicates, "20070414-image.png"));
            File.Copy(Path.Combine(FindRepositoryRoot(), "tests", "SampleImages", "20220910 - 1.jpg"),
                Path.Combine(input, "20220910-camera.jpg"));
            await File.WriteAllTextAsync(Path.Combine(input, "20070414-video.mp4"), "malformed video fixture");
            await File.WriteAllTextAsync(Path.Combine(input, "19991231-index.pe4"), "index fixture");
            await File.WriteAllTextAsync(Path.Combine(input, "20000101-notes.txt"), "unsupported fixture");
            await File.WriteAllTextAsync(Path.Combine(input, "Thumbs.db"), "excluded");

            var thumbnailArtifact = Path.Combine(input, "IMG_0010THM.JPG");
            await File.WriteAllTextAsync(thumbnailArtifact, "thumbnail fixture");

            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                new DirectorySetupService().OpenOrPreprocessAsync(input, csharpOutput, Path.Combine(root, "preview.db"),
                    preprocessorEngine: PreprocessorEngine.CSharpInProcess, approvePlan: (_, _) => Task.FromResult(false)));
            var result = await new DirectorySetupService().OpenOrPreprocessAsync(
                input, rustOutput, database, preprocessorEngine: PreprocessorEngine.RustCli,
                approvePlan: (preview, _) =>
                {
                    Assert.False(preview.Manifest.Settings.Execute);
                    Assert.Equal(6, preview.Manifest.Files.Count);
                    Assert.All(preview.Manifest.Files, file => Assert.False(File.Exists(file.PlannedDestination)));
                    Assert.False(File.Exists(database));
                    return Task.FromResult(true);
                });
            Assert.Equal(6, result.FileCount);
            Assert.True(result.Preprocessed);
            var csharpManifest = await new PreprocessingManifestReader().ReadAsync(Assert.Single(Directory.GetFiles(Path.Combine(csharpOutput, "Manifests"), "*.preview.json")));
            var rustManifest = await ReadManifestAsync(rustOutput);
            Assert.True(rustManifest.ExecutionCompleted);
            Assert.Equal("thumbnail fixture", await File.ReadAllTextAsync(thumbnailArtifact));
            Assert.Equal(csharpManifest.Files.Select(file => GetEvidence(file, csharpOutput)),
                rustManifest.Files.Select(file => GetEvidence(file, rustOutput)));

            var hashService = new FileSystemHashService();
            foreach (var file in rustManifest.Files)
            {
                Assert.Equal("Copied", file.ExecutionResult);
                Assert.Equal(file.Sha256Hash, await hashService.ComputeSha256Async(file.PlannedDestination));
            }

            await using var db = PhotoArchiveDbContextFactory.Create(database);
            Assert.Single(await db.DuplicateGroups.ToListAsync());
            var media = await db.ArchiveFiles.Where(file =>
                file.MediaKind == MediaKind.SupportedImage || file.MediaKind == MediaKind.SupportedVideo).ToListAsync();
            Assert.Equal(3, media.Count);
            Assert.All(media, file =>
            {
                Assert.Equal(ThumbnailStatus.Generated, file.ThumbnailStatus);
                Assert.True(File.Exists(file.ThumbnailPath));
            });
            Assert.Equal(3, await db.OperationLogs.CountAsync(log => log.OperationType == "Thumbnail" && log.Result == "Generated"));

            var setup = new SetupPageViewModel(database,
                new DirectorySetupSettingsStore(Path.Combine(root, "new-settings.json")));
            Assert.Equal(PreprocessorEngine.RustCli, setup.PreprocessorEngine);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<PreprocessingManifest> ReadManifestAsync(string output)
    {
        var path = Assert.Single(Directory.GetFiles(Path.Combine(output, "Manifests"), "*.json"),
            path => !path.EndsWith(".preview.json", StringComparison.Ordinal));
        return await new PreprocessingManifestReader().ReadAsync(path);
    }

    private static object GetEvidence(ManifestFileRecord file, string root) => new
    {
        file.SourcePath,
        Destination = Path.GetRelativePath(root, file.PlannedDestination),
        file.Sha256Hash,
        file.MediaKind,
        file.InferredDate,
        file.DateConfidence,
        file.DateSource,
        file.FileSizeBytes,
        file.DuplicateGroupId,
        file.CanonicalSourcePath
    };

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PhotoArchive.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("PhotoArchive repository root not found.");
    }

    private sealed class RustReleaseFactAttribute : FactAttribute
    {
        public RustReleaseFactAttribute()
        {
            var path = Path.Combine(FindRepositoryRoot(), "src", "PhotoArchive.Preprocessor", "target", "release", "Rust-preprocessor.exe");
            var windowsPath = Path.Combine(FindRepositoryRoot(), "src", "PhotoArchive.Preprocessor", "target", "x86_64-pc-windows-msvc", "release", "Rust-preprocessor.exe");
            if (!OperatingSystem.IsWindows() || (!File.Exists(path) && !File.Exists(windowsPath)))
            {
                Skip = "Build the Rust CLI release executable before running Windows preprocessor parity.";
            }
        }
    }
}
