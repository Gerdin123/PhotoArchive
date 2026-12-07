using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;
using PhotoArchive.Infrastructure;
using PhotoArchive.Infrastructure.Manifest;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.IntegrationTests;

public sealed class ManifestImportTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"photoarchive-manifest-import-{Guid.NewGuid():N}");
    private string Input => Path.Combine(root, "input");
    private string Output => Path.Combine(root, "output");
    private string Database => Path.Combine(root, "archive.db");

    [Fact]
    public async Task Imports_versioned_evidence_with_sources_offline_and_keeps_review_changes_on_retry()
    {
        var first = await CopiedFileAsync("photo.jpg", "photo data");
        var thumbnail = Path.Combine(Output, "Thumbnails", "photo.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(thumbnail)!);
        await File.WriteAllBytesAsync(thumbnail, [1]);
        first = first with
        {
            DateEvidence = new DateInferenceEvidence("photo.jpg", ExifDateTimeOriginal: first.InferredTakenDate, CameraMake: "Fixture", Width: 640),
            ThumbnailPath = thumbnail,
            ThumbnailStatus = ThumbnailStatus.Generated,
            PerceptualHash = "1111111111111111",
            AverageColorHex = "#010203"
        };
        var copy = await CopiedFileAsync("copy.jpg", "photo data");
        copy = copy with
        {
            IsDuplicate = true, MediaKind = MediaKind.Duplicate,
            DuplicateGroupId = first.Sha256Hash, CanonicalSourcePath = first.SourcePath
        };
        var path = await WriteAsync([copy, first]);

        var result = await ImportAsync(path);
        Assert.Equal(new PreprocessingImportResult(2, 2, 1, 3), result);
        await using var db = PhotoArchiveDbContextFactory.Create(Database);
        var canonical = await db.ArchiveFiles.SingleAsync(file => file.OriginalPath == first.SourcePath);
        Assert.Equal(first.FileSizeBytes, canonical.FileSizeBytes);
        Assert.Equal(thumbnail, canonical.ThumbnailPath);
        Assert.Equal(ThumbnailStatus.Generated, canonical.ThumbnailStatus);
        var metadata = await db.PhotoMetadata.SingleAsync(row => row.ArchiveFileId == canonical.Id);
        Assert.Equal(first.InferredTakenDate, metadata.ExifDateTimeOriginal);
        Assert.Equal("Fixture", metadata.CameraMake);
        Assert.Equal(640, metadata.Width);
        Assert.Equal("#010203", metadata.AverageColorHex);
        Assert.Equal("1111111111111111", metadata.PerceptualHash);
        Assert.Equal(canonical.Id, (await db.DuplicateGroups.SingleAsync()).CanonicalFileId);

        metadata.InferredTakenDate = first.InferredTakenDate!.Value.AddDays(1);
        await db.SaveChangesAsync();
        Assert.Equal(0, (await ImportAsync(path)).OperationLogs);
        await db.Entry(metadata).ReloadAsync();
        Assert.Equal(first.InferredTakenDate.Value.AddDays(1), metadata.InferredTakenDate);
        Assert.Equal(3, await db.OperationLogs.CountAsync(row => row.OperationType != "DatabaseUpgrade"));
        var upgrade = Assert.Single(await db.OperationLogs.Where(row => row.OperationType == "DatabaseUpgrade").ToListAsync());
        Assert.Equal("Completed", upgrade.Result);
    }

    [Fact]
    public async Task Reads_accessible_legacy_sources_and_keeps_offline_sources_importable()
    {
        var accessible = await CopiedFileAsync("accessible.jpg", "source");
        var offline = await CopiedFileAsync("offline.jpg", "offline");
        Directory.CreateDirectory(Input);
        await File.WriteAllTextAsync(accessible.SourcePath, "source");
        var path = await WriteAsync([accessible, offline]);
        await EditJsonAsync(path, json =>
        {
            json.Remove("SchemaVersion");
            json.Remove("ExecutionCompleted");
            foreach (var entry in json["Files"]!.AsArray())
            {
                entry!.AsObject().Remove("FileSizeBytes");
                entry.AsObject().Remove("DateEvidence");
            }
        });

        var reader = new FixtureMetadataReader();
        await new PreprocessingManifestImporter(reader).ImportAsync(path, Input, Output, Database);
        Assert.Equal([accessible.SourcePath], reader.Sources);
        await using var db = PhotoArchiveDbContextFactory.Create(Database);
        var accessibleRow = await db.ArchiveFiles.SingleAsync(file => file.OriginalPath == accessible.SourcePath);
        Assert.Equal(6, accessibleRow.FileSizeBytes);
        Assert.Equal("Legacy fixture", (await db.PhotoMetadata.FindAsync(accessibleRow.Id))!.CameraModel);
        Assert.Equal(0, (await db.ArchiveFiles.SingleAsync(file => file.OriginalPath == offline.SourcePath)).FileSizeBytes);
    }

    [Theory]
    [InlineData("Failed")]
    [InlineData("Planned")]
    [InlineData("InvalidDuplicate")]
    [InlineData("OutsideInput")]
    [InlineData("OutsideOutput")]
    [InlineData("MissingDestination")]
    [InlineData("RepeatedDestination")]
    [InlineData("NewerSchema")]
    [InlineData("Incomplete")]
    [InlineData("InvalidJson")]
    public async Task Rejects_invalid_manifest_before_opening_or_creating_database(string invalidCase)
    {
        var first = await CopiedFileAsync("first.jpg", "one");
        var second = await CopiedFileAsync("second.jpg", "two");
        second = invalidCase switch
        {
            "Failed" or "Planned" => second with { ExecutionResult = invalidCase },
            "InvalidDuplicate" => second with
            {
                IsDuplicate = true, MediaKind = MediaKind.Duplicate,
                CanonicalSourcePath = first.SourcePath, DuplicateGroupId = second.Sha256Hash
            },
            "OutsideInput" => second with { SourcePath = Path.Combine(root, "outside.jpg") },
            "OutsideOutput" => second with { DestinationPath = Path.Combine(root, "outside.jpg") },
            "RepeatedDestination" => second with { DestinationPath = first.DestinationPath },
            _ => second
        };

        var path = await WriteAsync([first, second]);
        if (invalidCase == "MissingDestination")
        {
            File.Delete(second.DestinationPath);
        }
        else if (invalidCase == "NewerSchema")
        {
            await EditJsonAsync(path, json => json["SchemaVersion"] = 1000);
        }
        else if (invalidCase == "Incomplete")
        {
            await EditJsonAsync(path, json => json["ExecutionCompleted"] = false);
        }
        else if (invalidCase == "InvalidJson")
        {
            await File.WriteAllTextAsync(path, "{");
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => ImportAsync(path));
        Assert.False(File.Exists(Database));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Rolls_back_every_row_if_a_database_write_fails()
    {
        var path = await WriteAsync([await CopiedFileAsync("first.jpg", "one"), await CopiedFileAsync("second.jpg", "two")]);
        await using var db = PhotoArchiveDbContextFactory.Create(Database);
        await db.Database.MigrateAsync();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER reject_manifest_log BEFORE INSERT ON OperationLogs
            WHEN NEW.SourcePath LIKE '%second.jpg'
            BEGIN
                SELECT RAISE(ABORT, 'fixture rejected second log');
            END
            """);

        await Assert.ThrowsAsync<DbUpdateException>(() => ImportAsync(path));
        Assert.Empty(await db.ArchiveFiles.ToListAsync());
        Assert.Empty(await db.PhotoMetadata.ToListAsync());
        Assert.Empty(await db.OperationLogs.ToListAsync());
    }

    [Theory]
    [InlineData(PreprocessorEngine.CSharpInProcess)]
    [InlineData(PreprocessorEngine.CSharpCli)]
    public async Task Setup_keeps_manifest_and_leaves_database_unchanged_when_some_copies_fail(PreprocessorEngine engine)
    {
        Directory.CreateDirectory(Input);
        await File.WriteAllTextAsync(Path.Combine(Input, "20070414-first.txt"), "first");
        await File.WriteAllTextAsync(Path.Combine(Input, "20070414-second.txt"), "second");
        Directory.CreateDirectory(Path.Combine(Output, "Unsupported", "2000-2009", "2007", "20070414-second.txt"));
        await using (var db = PhotoArchiveDbContextFactory.Create(Database))
        {
            await db.Database.MigrateAsync();
            db.Tags.Add(new Tag { Name = "Keep me" });
            await db.SaveChangesAsync();
        }

        SqliteConnection.ClearAllPools();
        var originalDatabase = await File.ReadAllBytesAsync(Database);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new DirectorySetupService().OpenOrPreprocessAsync(Input, Output, Database, preprocessorEngine: engine));
        Assert.Contains("failed operation", failure.Message);
        var manifestPath = Assert.Single(Directory.GetFiles(Path.Combine(Output, "Manifests"), "*.json"));
        var manifest = await new PreprocessingManifestReader().ReadAsync(manifestPath);
        Assert.True(manifest.ExecutionCompleted);
        Assert.Contains(manifest.Files, file => file.ExecutionResult == "Copied");
        Assert.Contains(manifest.Files, file => file.ExecutionResult == "Failed" && !string.IsNullOrEmpty(file.Error));
        Assert.Equal(originalDatabase, await File.ReadAllBytesAsync(Database));
        Assert.Equal("second", await File.ReadAllTextAsync(Path.Combine(Input, "20070414-second.txt")));
    }

    [Theory]
    [InlineData(PreprocessorEngine.CSharpInProcess, false)]
    [InlineData(PreprocessorEngine.CSharpCli, false)]
    [InlineData(PreprocessorEngine.CSharpInProcess, true)]
    [InlineData(PreprocessorEngine.CSharpCli, true)]
    public async Task Force_clean_preserves_the_existing_archive_when_preview_is_declined_or_becomes_stale(
        PreprocessorEngine engine, bool changeSource)
    {
        Directory.CreateDirectory(Input);
        var source = Path.Combine(Input, "20070414-source.txt");
        await File.WriteAllTextAsync(source, "before");
        var existingOutput = Path.Combine(Output, "Unsupported", "2000-2009", "2007", Path.GetFileName(source));
        Directory.CreateDirectory(Path.GetDirectoryName(existingOutput)!);
        await File.WriteAllTextAsync(existingOutput, "old archive copy");
        var auditDirectory = Path.Combine(Output, "Manifests");
        Directory.CreateDirectory(auditDirectory);
        var previousAudit = Path.Combine(auditDirectory, "preprocessing-previous.json");
        await File.WriteAllTextAsync(previousAudit, "previous audit");
        await using (var db = PhotoArchiveDbContextFactory.Create(Database))
        {
            await db.Database.MigrateAsync();
            db.Tags.Add(new Tag { Name = "Keep me" });
            await db.SaveChangesAsync();
        }

        SqliteConnection.ClearAllPools();
        var originalDatabase = await File.ReadAllBytesAsync(Database);
        var run = new DirectorySetupService().OpenOrPreprocessAsync(
            Input, Output, Database, forceClean: true, preprocessorEngine: engine,
            approvePlan: async (preview, _) =>
            {
                Assert.True(preview.ReplacingArchive);
                Assert.False(preview.Manifest.Settings.Execute);
                Assert.Equal(existingOutput, Assert.Single(preview.Manifest.Files).PlannedDestination);
                Assert.Equal("old archive copy", await File.ReadAllTextAsync(existingOutput));
                Assert.Equal(originalDatabase, await File.ReadAllBytesAsync(Database));
                if (changeSource)
                {
                    await File.WriteAllTextAsync(source, "change");
                }

                return changeSource;
            });
        if (changeSource)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => run);
            Assert.Contains("approved plan no longer matches", error.Message);
        }
        else
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => run);
        }

        Assert.Equal("old archive copy", await File.ReadAllTextAsync(existingOutput));
        Assert.Equal("previous audit", await File.ReadAllTextAsync(previousAudit));
        Assert.Equal(originalDatabase, await File.ReadAllBytesAsync(Database));
        Assert.Single(Directory.GetFiles(auditDirectory, "*.preview.json"));
    }

    private Task<PreprocessingImportResult> ImportAsync(string path)
    {
        return new PreprocessingManifestImporter().ImportAsync(path, Input, Output, Database);
    }

    private Task<string> WriteAsync(IReadOnlyList<PlannedFileOperation> files)
    {
        return new PreprocessingManifestWriter().WriteAsync(new OutputPlan(
            new PreprocessingSettings(Input, Output, Execute: true), DateTimeOffset.UtcNow, files, ExecutionCompleted: true));
    }

    private async Task<PlannedFileOperation> CopiedFileAsync(string name, string contents)
    {
        var destination = Path.Combine(Output, "Photos", name);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllTextAsync(destination, contents);
        var bytes = await File.ReadAllBytesAsync(destination);
        return new PlannedFileOperation(
            Path.Combine(Input, name), destination, MediaKind.SupportedImage, Convert.ToHexString(SHA256.HashData(bytes)),
            new DateTimeOffset(2007, 4, 14, 9, 30, 0, TimeSpan.Zero), DateConfidence.High, "EXIF:DateTimeOriginal",
            false, null, null, "Copied", FileSizeBytes: bytes.Length);
    }

    private static async Task EditJsonAsync(string path, Action<JsonObject> edit)
    {
        var json = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        edit(json);
        await File.WriteAllTextAsync(path, json.ToJsonString());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FixtureMetadataReader : IMetadataReader
    {
        public List<string> Sources { get; } = [];

        public Task<DateInferenceEvidence> ReadDateEvidenceAsync(ScannedFile file, CancellationToken cancellationToken = default)
        {
            Sources.Add(file.FullPath);
            return Task.FromResult(new DateInferenceEvidence(file.OriginalFileName, CameraModel: "Legacy fixture"));
        }
    }
}
