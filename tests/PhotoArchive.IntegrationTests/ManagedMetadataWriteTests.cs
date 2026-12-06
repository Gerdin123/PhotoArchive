using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;
using PhotoArchive.Infrastructure.Metadata;
using PhotoArchive.Infrastructure.Persistence;
using SkiaSharp;

namespace PhotoArchive.IntegrationTests;

public sealed class ManagedMetadataWriteTests
{
    [Fact]
    public async Task Confirmed_embedding_preserves_original_pixels_and_unrelated_metadata_and_keeps_a_verified_backup()
    {
        using var fixture = await Fixture.CreateAsync();
        await ExifToolAsync(["-overwrite_original", "-EXIF:Make=Fixture Camera", "-EXIF:Orientation#=6", "-XMP-dc:Description=Keep this description", fixture.Original]);
        File.Copy(fixture.Original, fixture.Managed, overwrite: true);
        var before = await File.ReadAllBytesAsync(fixture.Managed);
        using var decodedBefore = SKBitmap.Decode(before);
        await new PhotoReviewRepository(fixture.Database).WriteEmbeddedImageMetadataAsync(fixture.Id, confirmed: true);
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Original));
        Assert.NotEqual(before, await File.ReadAllBytesAsync(fixture.Managed));
        using var decodedAfter = SKBitmap.Decode(fixture.Managed);
        Assert.Equal(decodedBefore.Pixels, decodedAfter.Pixels);
        var json = await ExifToolAsync(["-json", "-G1", "-EXIF:Make", "-EXIF:Orientation", "-XMP-dc:Description", "-XMP-dc:Title", "-XMP-dc:Subject",
            "-EXIF:DateTimeOriginal", "-EXIF:OffsetTimeOriginal", fixture.Managed]);
        using var metadata = JsonDocument.Parse(json);
        var row = metadata.RootElement[0];
        Assert.Equal("Fixture Camera", row.GetProperty("IFD0:Make").GetString());
        Assert.Equal("Rotate 90 CW", row.GetProperty("IFD0:Orientation").GetString());
        Assert.Equal("Keep this description", row.GetProperty("XMP-dc:Description").GetString());
        Assert.Equal("Årets bild <&>", row.GetProperty("XMP-dc:Title").GetString());
        Assert.Equal("2020:06:02 03:04:05", row.GetProperty("ExifIFD:DateTimeOriginal").GetString());
        Assert.Equal("+02:00", row.GetProperty("ExifIFD:OffsetTimeOriginal").GetString());
        var log = Assert.Single(await fixture.LogsAsync(), log => log.OperationType == "EmbeddedMetadataWrite");
        Assert.Equal("Written", log.Result);
        var audit = JsonSerializer.Deserialize<MetadataWriteAudit>(log.ErrorMessage!)!;
        Assert.Equal(before, await File.ReadAllBytesAsync(audit.Backup));
        Assert.Equal(Hash(before), audit.PreviousHash);
        Assert.Equal(Hash(await File.ReadAllBytesAsync(fixture.Managed)), audit.WrittenHash);
        Assert.False(File.Exists(audit.Stage));
        Assert.False(File.Exists(audit.Rollback));
        await using var context = fixture.Context();
        Assert.Single(await context.ManualCorrections.Where(row => row.FieldName == "EmbeddedDateTimeOriginal").ToListAsync());
    }

    [Fact]
    public async Task Embedding_clears_title_and_tags_without_removing_other_metadata()
    {
        using var fixture = await Fixture.CreateAsync();
        var service = new ManagedMetadataWriteService(fixture.Database);
        await service.WriteAsync(fixture.Id, MetadataWriteMode.EmbeddedJpeg, true);
        await using (var context = fixture.Context())
        {
            (await context.PhotoMetadata.SingleAsync()).Title = null;
            context.PhotoTags.RemoveRange(context.PhotoTags);
            await context.SaveChangesAsync();
        }
        await service.WriteAsync(fixture.Id, MetadataWriteMode.EmbeddedJpeg, true);
        var json = await ExifToolAsync(["-json", "-XMP-dc:Title", "-XMP-dc:Subject", "-EXIF:ImageDescription", fixture.Managed]);
        using var document = JsonDocument.Parse(json);
        Assert.True(!document.RootElement[0].TryGetProperty("Title", out var title) || string.IsNullOrEmpty(title.GetString()));
        Assert.DoesNotContain("Subject", json);
        Assert.True(!document.RootElement[0].TryGetProperty("ImageDescription", out var description) || string.IsNullOrEmpty(description.GetString()));
        Assert.Equal(2, Directory.GetFiles(fixture.Root, "*.jpg", SearchOption.AllDirectories).Count(path => path.Contains("MetadataBackups")));
    }

    [Theory]
    [InlineData("no-copy")]
    [InlineData("original-path")]
    [InlineData("deleted")]
    [InlineData("unsupported")]
    [InlineData("not-jpeg")]
    [InlineData("missing-copy")]
    public async Task Unsafe_or_unsupported_targets_are_rejected_before_files_change(string scenario)
    {
        using var fixture = await Fixture.CreateAsync();
        var original = await File.ReadAllBytesAsync(fixture.Original);
        await using (var context = fixture.Context())
        {
            var file = await context.ArchiveFiles.SingleAsync();
            switch (scenario)
            {
                case "no-copy": file.CurrentPath = null; break;
                case "original-path": file.CurrentPath = fixture.Original; break;
                case "deleted": file.Status = ArchiveFileStatus.Deleted; break;
                case "unsupported": file.MediaKind = MediaKind.Unsupported; break;
                case "not-jpeg": file.CurrentPath = Path.ChangeExtension(fixture.Managed, ".png"); File.Copy(fixture.Managed, file.CurrentPath); break;
                case "missing-copy": File.Delete(fixture.Managed); break;
            }
            await context.SaveChangesAsync();
        }
        await Assert.ThrowsAnyAsync<Exception>(() => new ManagedMetadataWriteService(fixture.Database).WriteAsync(fixture.Id, MetadataWriteMode.EmbeddedJpeg, true));
        Assert.Equal(original, await File.ReadAllBytesAsync(fixture.Original));
        Assert.Empty(await fixture.LogsAsync());
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "MetadataBackups")));
    }

    [Fact]
    public async Task Embedding_requires_separate_confirmation()
    {
        using var fixture = await Fixture.CreateAsync();
        var before = await File.ReadAllBytesAsync(fixture.Managed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new PhotoReviewRepository(fixture.Database).WriteEmbeddedImageMetadataAsync(fixture.Id, false));
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Managed));
        Assert.Empty(await fixture.LogsAsync());
    }

    [Fact]
    public async Task Default_sidecar_preserves_both_images_and_backs_up_the_previous_sidecar()
    {
        using var fixture = await Fixture.CreateAsync();
        var before = await File.ReadAllBytesAsync(fixture.Managed);
        var repository = new PhotoReviewRepository(fixture.Database);
        await repository.WriteImageMetadataAsync(fixture.Id);
        var sidecar = XmpSidecarMetadataWriter.GetSidecarPath(fixture.Managed);
        var first = await File.ReadAllBytesAsync(sidecar);
        Assert.Contains("Årets bild &lt;&amp;&gt;", await File.ReadAllTextAsync(sidecar));
        await repository.UpdateTitleAsync(fixture.Id, "Second title");
        await repository.WriteImageMetadataAsync(fixture.Id);
        Assert.Contains("Second title", await File.ReadAllTextAsync(sidecar));
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Managed));
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Original));
        var logs = (await fixture.LogsAsync()).Where(row => row.OperationType == "XmpSidecarMetadataWrite").ToList();
        Assert.Equal(2, logs.Count);
        var backedUp = Assert.Single(logs.Select(log => JsonSerializer.Deserialize<MetadataWriteAudit>(log.ErrorMessage!)!), row => row.PreviousHash is not null);
        Assert.Equal(first, await File.ReadAllBytesAsync(backedUp.Backup));
    }

    [Fact]
    public async Task Sidecar_writes_title_and_tags_for_unknown_dates_without_inventing_a_date()
    {
        using var fixture = await Fixture.CreateAsync();
        await using (var context = fixture.Context())
        {
            (await context.PhotoMetadata.SingleAsync()).InferredTakenDate = null;
            await context.SaveChangesAsync();
        }
        await new PhotoReviewRepository(fixture.Database).WriteImageMetadataAsync(fixture.Id);
        var sidecar = await File.ReadAllTextAsync(XmpSidecarMetadataWriter.GetSidecarPath(fixture.Managed));
        Assert.Contains("Årets bild", sidecar);
        Assert.Contains("Familj", sidecar);
        Assert.DoesNotContain("DateTimeOriginal>", sidecar);
        await using var verification = fixture.Context();
        Assert.Empty(await verification.ManualCorrections.ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_or_cancelled_writer_leaves_target_and_original_unchanged_with_a_verified_backup(bool cancel)
    {
        using var fixture = await Fixture.CreateAsync();
        var before = await File.ReadAllBytesAsync(fixture.Managed);
        var service = new ManagedMetadataWriteService(fixture.Database, new DelegateWriter(async request =>
        {
            await File.WriteAllTextAsync(request.FilePath, "broken staging file");
            if (cancel) throw new OperationCanceledException();
            throw new IOException("Fixture writer failed");
        }));
        await Assert.ThrowsAnyAsync<Exception>(() => service.WriteAsync(fixture.Id, MetadataWriteMode.EmbeddedJpeg, true));
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Managed));
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Original));
        var log = Assert.Single(await fixture.LogsAsync(), row => row.OperationType == "EmbeddedMetadataWrite");
        Assert.Equal(cancel ? "Cancelled" : "Failed", log.Result);
        var audit = JsonSerializer.Deserialize<MetadataWriteAudit>(log.ErrorMessage!)!;
        Assert.Equal(before, await File.ReadAllBytesAsync(audit.Backup));
        Assert.False(File.Exists(audit.Stage));
    }

    [Fact]
    public async Task Backup_failure_prevents_writer_execution()
    {
        using var fixture = await Fixture.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "MetadataBackups"), "blocked directory");
        var called = false;
        var service = new ManagedMetadataWriteService(fixture.Database, new DelegateWriter(_ => { called = true; return Task.CompletedTask; }));
        await Assert.ThrowsAnyAsync<IOException>(() => service.WriteAsync(fixture.Id, MetadataWriteMode.EmbeddedJpeg, true));
        Assert.False(called);
        Assert.Equal(await File.ReadAllBytesAsync(fixture.Original), await File.ReadAllBytesAsync(fixture.Managed));
    }

    [Fact]
    public async Task Concurrent_replacement_is_retained_and_never_silently_overwritten()
    {
        using var fixture = await Fixture.CreateAsync();
        var before = await File.ReadAllBytesAsync(fixture.Original);
        var changed = new byte[] { 1, 2, 3, 4 };
        var service = new ManagedMetadataWriteService(fixture.Database, new DelegateWriter(async request =>
        {
            var external = fixture.Managed + ".external";
            await File.WriteAllBytesAsync(external, changed);
            File.Replace(external, fixture.Managed, null);
            await File.AppendAllTextAsync(request.FilePath, "staged write");
        }));
        await Assert.ThrowsAsync<IOException>(() => service.WriteAsync(fixture.Id, MetadataWriteMode.EmbeddedJpeg, true));
        Assert.Equal(changed, await File.ReadAllBytesAsync(fixture.Managed));
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Original));
        Assert.Contains(await fixture.LogsAsync(), log => log.Result == "RecoveryRequired");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.WriteAsync(fixture.Id, MetadataWriteMode.EmbeddedJpeg, true));
    }

    [Fact]
    public async Task Failed_database_commit_rolls_back_the_published_file_and_does_not_record_a_date_change()
    {
        using var fixture = await Fixture.CreateAsync();
        var before = await File.ReadAllBytesAsync(fixture.Managed);
        await using (var context = fixture.Context())
            await context.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailMetadataCommit BEFORE UPDATE OF Result ON OperationLogs WHEN NEW.Result = 'Written' BEGIN SELECT RAISE(FAIL, 'fixture commit failure'); END;");
        var service = new ManagedMetadataWriteService(fixture.Database, new DelegateWriter(request => File.AppendAllTextAsync(request.FilePath, "test metadata")));
        await Assert.ThrowsAsync<DbUpdateException>(() => service.WriteAsync(fixture.Id, MetadataWriteMode.EmbeddedJpeg, true));
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Managed));
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Original));
        Assert.Contains(await fixture.LogsAsync(), log => log.Result == "Failed");
        await using var verification = fixture.Context();
        Assert.Empty(await verification.ManualCorrections.ToListAsync());
    }

    [Theory]
    [InlineData("before-publish")]
    [InlineData("after-publish")]
    [InlineData("without-rollback")]
    [InlineData("changed-target")]
    [InlineData("corrupt-backup")]
    public async Task Opening_an_archive_recovers_interrupted_writes_only_when_the_recorded_hashes_match(string scenario)
    {
        using var fixture = await Fixture.CreateAsync();
        var before = await File.ReadAllBytesAsync(fixture.Managed);
        var id = Guid.NewGuid();
        var stage = Path.Combine(Path.GetDirectoryName(fixture.Managed)!, $".photoarchive-metadata-{id:N}.jpg");
        var backup = Path.Combine(fixture.Root, "MetadataBackups", fixture.Id.ToString("N"), id.ToString("N") + ".jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        await File.WriteAllBytesAsync(backup, before);
        var after = before.Concat(new byte[] { 1, 2 }).ToArray();
        await File.WriteAllBytesAsync(stage, after);
        var audit = new MetadataWriteAudit(fixture.Id, MetadataWriteMode.EmbeddedJpeg, fixture.Original, fixture.Managed, fixture.Managed,
            stage, backup, stage + ".previous", Hash(before), Hash(before), Hash(after));
        if (scenario != "before-publish") File.Replace(stage, fixture.Managed, audit.Rollback);
        if (scenario is "without-rollback" or "corrupt-backup") File.Delete(audit.Rollback);
        if (scenario == "corrupt-backup") await File.WriteAllTextAsync(backup, "invalid backup");
        if (scenario == "changed-target") await File.WriteAllTextAsync(fixture.Managed, "external edit");
        await using (var context = fixture.Context())
        {
            context.OperationLogs.Add(new OperationLog { Id = id, OperationType = "EmbeddedMetadataWrite", SourcePath = fixture.Managed,
                DestinationPath = fixture.Managed, Result = "Prepared", ErrorMessage = JsonSerializer.Serialize(audit) });
            await context.SaveChangesAsync();
        }
        var repository = new PhotoReviewRepository(fixture.Database);
        await repository.InitializeAsync();
        await repository.InitializeAsync(); // Recovery is idempotent.
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Original));
        var problem = scenario is "changed-target" or "corrupt-backup";
        Assert.Equal(problem ? "RecoveryRequired" : "Recovered", (await fixture.LogsAsync()).Single(log => log.Id == id).Result);
        if (!problem) Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Managed));
        if (scenario == "changed-target") Assert.Equal("external edit", await File.ReadAllTextAsync(fixture.Managed));
        if (scenario == "corrupt-backup") Assert.Equal(after, await File.ReadAllBytesAsync(fixture.Managed));
    }

    [Fact]
    public async Task Invalid_jpeg_and_missing_exiftool_do_not_modify_managed_files()
    {
        using var fixture = await Fixture.CreateAsync();
        var writer = new ExifToolJpegMetadataWriter("photoarchive-missing-exiftool.exe");
        var service = new ManagedMetadataWriteService(fixture.Database, writer);
        var before = await File.ReadAllBytesAsync(fixture.Managed);
        await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(() => service.WriteAsync(fixture.Id, MetadataWriteMode.EmbeddedJpeg, true));
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Managed));
        await File.WriteAllTextAsync(fixture.Managed, "not jpeg");
        await Assert.ThrowsAsync<InvalidDataException>(() => new ManagedMetadataWriteService(fixture.Database).WriteAsync(fixture.Id, MetadataWriteMode.EmbeddedJpeg, true));
        Assert.Equal("not jpeg", await File.ReadAllTextAsync(fixture.Managed));
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Original));
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    [Fact]
    public async Task Insufficient_space_stops_before_creating_a_backup_or_calling_the_writer()
    {
        using var fixture = await Fixture.CreateAsync();
        var called = false;
        var service = new ManagedMetadataWriteService(fixture.Database, new DelegateWriter(_ => { called = true; return Task.CompletedTask; }), _ => 0);
        await Assert.ThrowsAsync<IOException>(() => service.WriteAsync(fixture.Id, MetadataWriteMode.EmbeddedJpeg, true));
        Assert.False(called);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "MetadataBackups")));
        Assert.Equal(await File.ReadAllBytesAsync(fixture.Original), await File.ReadAllBytesAsync(fixture.Managed));
        Assert.Contains(await fixture.LogsAsync(), log => log.Result == "Failed");
    }

    [Fact]
    public async Task Unicode_paths_and_multiline_values_round_trip_without_becoming_tool_options()
    {
        using var fixture = await Fixture.CreateAsync();
        var unicodePath = Path.Combine(Path.GetDirectoryName(fixture.Managed)!, "åäö-日本.jpg");
        File.Move(fixture.Managed, unicodePath);
        const string title = "First line\n-EXIF:Artist=Injected\nÅäö 日本";
        await using (var context = fixture.Context())
        {
            (await context.ArchiveFiles.SingleAsync()).CurrentPath = unicodePath;
            (await context.PhotoMetadata.SingleAsync()).Title = title;
            (await context.Tags.SingleAsync()).Name = "Familj\n-EXIF:Artist=Injected";
            await context.SaveChangesAsync();
        }
        await new PhotoReviewRepository(fixture.Database).WriteEmbeddedImageMetadataAsync(fixture.Id, true);
        File.Copy(unicodePath, fixture.Managed);
        using var document = JsonDocument.Parse(await ExifToolAsync(["-json", "-XMP-dc:Title", "-EXIF:Artist", fixture.Managed]));
        Assert.Equal(title, document.RootElement[0].GetProperty("Title").GetString());
        Assert.False(document.RootElement[0].TryGetProperty("Artist", out _));
    }

    [Fact]
    public async Task Interrupted_first_sidecar_write_removes_only_the_new_sidecar()
    {
        using var fixture = await Fixture.CreateAsync();
        var id = Guid.NewGuid();
        var destination = XmpSidecarMetadataWriter.GetSidecarPath(fixture.Managed);
        var stage = Path.Combine(Path.GetDirectoryName(destination)!, $".photoarchive-metadata-{id:N}.xmp");
        var backup = Path.Combine(fixture.Root, "MetadataBackups", fixture.Id.ToString("N"), id.ToString("N") + ".xmp");
        await File.WriteAllTextAsync(destination, "interrupted sidecar");
        var audit = new MetadataWriteAudit(fixture.Id, MetadataWriteMode.XmpSidecar, fixture.Original, fixture.Managed, destination, stage, backup,
            stage + ".previous", Hash(await File.ReadAllBytesAsync(fixture.Managed)), null, Hash(await File.ReadAllBytesAsync(destination)));
        await using (var context = fixture.Context())
        {
            context.OperationLogs.Add(new OperationLog { Id = id, OperationType = "XmpSidecarMetadataWrite", SourcePath = fixture.Managed, DestinationPath = destination,
                Result = "Prepared", ErrorMessage = JsonSerializer.Serialize(audit) });
            await context.SaveChangesAsync();
        }
        await new PhotoReviewRepository(fixture.Database).InitializeAsync();
        Assert.False(File.Exists(destination));
        Assert.Equal(await File.ReadAllBytesAsync(fixture.Original), await File.ReadAllBytesAsync(fixture.Managed));
        Assert.Equal("Recovered", Assert.Single(await fixture.LogsAsync()).Result);
    }

    [Fact]
    public async Task Sidecar_updates_preserve_other_namespaces_and_attributes()
    {
        using var fixture = await Fixture.CreateAsync();
        var path = XmpSidecarMetadataWriter.GetSidecarPath(fixture.Managed);
        const string previous = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description rdf:about='' xmlns:dc='http://purl.org/dc/elements/1.1/' xmlns:fixture='urn:fixture' fixture:camera='Preserved' dc:title='Previous title'><dc:description>Keep description</dc:description><dc:subject><rdf:Bag><rdf:li>Old tag</rdf:li></rdf:Bag></dc:subject></rdf:Description></rdf:RDF></x:xmpmeta>";
        await File.WriteAllTextAsync(path, previous);
        await new PhotoReviewRepository(fixture.Database).WriteImageMetadataAsync(fixture.Id);
        var updated = await File.ReadAllTextAsync(path);
        Assert.Contains("Keep description", updated);
        Assert.Contains("fixture:camera=\"Preserved\"", updated);
        Assert.Contains("Årets bild", updated);
        Assert.Contains("Familj", updated);
        Assert.DoesNotContain("Previous title", updated);
        Assert.DoesNotContain("Old tag", updated);
    }

    [Theory]
    [InlineData("partial XML")]
    [InlineData("<!DOCTYPE x [<!ENTITY fixture SYSTEM 'file:///not-a-file'>]><x>&fixture;</x>")]
    public async Task Invalid_sidecars_are_preserved_with_a_backup_and_no_publication(string content)
    {
        using var fixture = await Fixture.CreateAsync();
        var path = XmpSidecarMetadataWriter.GetSidecarPath(fixture.Managed);
        await File.WriteAllTextAsync(path, content);
        await Assert.ThrowsAsync<System.Xml.XmlException>(() => new PhotoReviewRepository(fixture.Database).WriteImageMetadataAsync(fixture.Id));
        Assert.Equal(content, await File.ReadAllTextAsync(path));
        var log = Assert.Single(await fixture.LogsAsync(), log => log.OperationType == "XmpSidecarMetadataWrite");
        Assert.Equal("Failed", log.Result);
        Assert.Equal(content, await File.ReadAllTextAsync(JsonSerializer.Deserialize<MetadataWriteAudit>(log.ErrorMessage!)!.Backup));
    }

    [Fact]
    public async Task Unknown_database_date_preserves_existing_embedded_capture_date()
    {
        using var fixture = await Fixture.CreateAsync();
        await ExifToolAsync(["-overwrite_original", "-EXIF:DateTimeOriginal=2004:03:02 01:02:03", fixture.Managed]);
        await using (var context = fixture.Context())
        {
            (await context.PhotoMetadata.SingleAsync()).InferredTakenDate = null;
            await context.SaveChangesAsync();
        }
        await new PhotoReviewRepository(fixture.Database).WriteEmbeddedImageMetadataAsync(fixture.Id, true);
        Assert.Contains("2004:03:02 01:02:03", await ExifToolAsync(["-json", "-EXIF:DateTimeOriginal", fixture.Managed]));
        await using var verification = fixture.Context();
        Assert.Empty(await verification.ManualCorrections.ToListAsync());
    }

    [Fact]
    public async Task Invalid_recovery_paths_never_restore_over_the_original()
    {
        using var fixture = await Fixture.CreateAsync();
        var before = await File.ReadAllBytesAsync(fixture.Original);
        var audit = new MetadataWriteAudit(fixture.Id, MetadataWriteMode.EmbeddedJpeg, fixture.Original, fixture.Managed, fixture.Original,
            fixture.Original, fixture.Original, fixture.Original, Hash(before), Hash(before), Hash(before));
        await using (var context = fixture.Context())
        {
            context.OperationLogs.Add(new OperationLog { OperationType = "EmbeddedMetadataWrite", SourcePath = fixture.Managed, DestinationPath = fixture.Original,
                Result = "Prepared", ErrorMessage = JsonSerializer.Serialize(audit) });
            await context.SaveChangesAsync();
        }
        await new PhotoReviewRepository(fixture.Database).InitializeAsync();
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Original));
        Assert.Contains(await fixture.LogsAsync(), log => log.Result == "RecoveryRequired");
    }

    private static async Task<string> ExifToolAsync(IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo("exiftool") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(true); throw; }
        await Task.WhenAll(output, error);
        Assert.True(process.ExitCode == 0, error.Result);
        return output.Result;
    }

    private sealed class DelegateWriter(Func<MetadataWriteRequest, Task> write) : IMetadataWriter
    {
        public Task WriteAsync(MetadataWriteRequest request, CancellationToken cancellationToken = default) => write(request);
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), $"photoarchive-managed-metadata-{Guid.NewGuid():N}");
        public string Database => Path.Combine(Root, "archive.db");
        public string Original => Path.Combine(Root, "original", "fixture.jpg");
        public string Managed => Path.Combine(Root, "managed", "fixture.jpg");
        public Guid Id { get; } = Guid.NewGuid();
        public PhotoArchiveDbContext Context() => PhotoArchiveDbContextFactory.Create(Database);
        public async Task<List<OperationLog>> LogsAsync() { await using var context = Context(); return await context.OperationLogs.ToListAsync(); }
        public static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture();
            Directory.CreateDirectory(Path.GetDirectoryName(fixture.Original)!);
            Directory.CreateDirectory(Path.GetDirectoryName(fixture.Managed)!);
            using (var bitmap = new SKBitmap(32, 24))
            {
                bitmap.Erase(SKColors.CadetBlue);
                using var image = SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
                await File.WriteAllBytesAsync(fixture.Original, data.ToArray());
            }
            File.Copy(fixture.Original, fixture.Managed);
            await using var context = fixture.Context();
            await context.Database.MigrateAsync();
            context.ArchiveFiles.Add(new ArchiveFile { Id = fixture.Id, OriginalPath = fixture.Original, CurrentPath = fixture.Managed,
                OriginalFileName = "fixture.jpg", Extension = ".jpg", MediaKind = MediaKind.SupportedImage, Status = ArchiveFileStatus.Processed,
                FileSizeBytes = new FileInfo(fixture.Managed).Length, Sha256Hash = Hash(await File.ReadAllBytesAsync(fixture.Managed)) });
            context.PhotoMetadata.Add(new PhotoMetadata { ArchiveFileId = fixture.Id, InferredTakenDate = new(2020, 6, 2, 3, 4, 5, TimeSpan.FromHours(2)),
                DateConfidence = DateConfidence.High, Title = "Årets bild <&>" });
            var tag = new Tag { Name = "Familj", Type = TagType.Person };
            context.Tags.Add(tag);
            context.PhotoTags.Add(new PhotoTag { ArchiveFileId = fixture.Id, TagId = tag.Id });
            await context.SaveChangesAsync();
            return fixture;
        }
        public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(Root, recursive: true); }
    }
}
