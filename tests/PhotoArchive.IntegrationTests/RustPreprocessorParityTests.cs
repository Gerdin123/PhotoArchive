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

            var csharp = await CliArgumentTests.RunAsync("--input", input, "--output", csharpOutput);
            Assert.True(csharp.ExitCode == 0, csharp.Error);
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
            var csharpManifest = await ReadManifestAsync(csharpOutput);
            var rustManifest = await ReadManifestAsync(rustOutput);
            Assert.True(rustManifest.ExecutionCompleted);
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
            if (!OperatingSystem.IsWindows() || !File.Exists(path))
            {
                Skip = "Build the Rust CLI release executable before running Windows preprocessor parity.";
            }
        }
    }
}
