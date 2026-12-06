using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.IntegrationTests;

public sealed class ArchiveFileLifecycleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Original_only_rows_are_hidden_and_restored_without_moving_the_original(bool samePath)
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.SetPathAsync(samePath ? fixture.Original : null);
        var result = await fixture.Service.DeleteAsync(fixture.Id);
        Assert.True(result.Succeeded);
        Assert.Contains("original stayed in place", result.Message);
        Assert.Equal("original bytes", await File.ReadAllTextAsync(fixture.Original));
        Assert.False(Directory.Exists(fixture.DeletedRoot));
        Assert.Equal(ArchiveFileStatus.Deleted, (await fixture.FileAsync()).Status);
        Assert.Equal("NoManagedCopy", Assert.Single(await fixture.LogsAsync()).Result);
        Assert.True((await fixture.Service.RestoreAsync(fixture.Id)).Succeeded);
        Assert.Equal(ArchiveFileStatus.Processed, (await fixture.FileAsync()).Status);
        Assert.Equal(samePath ? fixture.Original : null, (await fixture.FileAsync()).CurrentPath);
        Assert.Equal("original bytes", await File.ReadAllTextAsync(fixture.Original));
    }

    [Theory]
    [InlineData(MediaKind.SupportedImage, ArchiveFileStatus.Processed, ".jpg")]
    [InlineData(MediaKind.SupportedVideo, ArchiveFileStatus.NeedsReview, ".mp4")]
    [InlineData(MediaKind.Duplicate, ArchiveFileStatus.Duplicate, ".jpg")]
    public async Task Delete_restore_round_trip_preserves_bytes_status_and_audits_and_is_idempotent(MediaKind kind, ArchiveFileStatus status, string extension)
    {
        using var fixture = await Fixture.CreateAsync(kind, status, extension);
        Assert.True((await fixture.Service.DeleteAsync(fixture.Id)).Succeeded);
        var deleted = await fixture.FileAsync();
        Assert.StartsWith(fixture.DeletedRoot, deleted.CurrentPath);
        Assert.False(File.Exists(fixture.Managed));
        Assert.Equal("managed bytes", await File.ReadAllTextAsync(deleted.CurrentPath!));
        Assert.False((await fixture.Service.DeleteAsync(fixture.Id)).Changed);
        Assert.True((await fixture.Service.RestoreAsync(fixture.Id)).Succeeded);
        Assert.False((await fixture.Service.RestoreAsync(fixture.Id)).Changed);
        var restored = await fixture.FileAsync();
        Assert.Equal(fixture.Managed, restored.CurrentPath);
        Assert.Equal(status, restored.Status);
        Assert.Equal("managed bytes", await File.ReadAllTextAsync(restored.CurrentPath!));
        Assert.Equal("original bytes", await File.ReadAllTextAsync(fixture.Original));
        Assert.Equal(2, (await fixture.LogsAsync()).Count(log => log.Result == "Moved"));
    }

    [Theory]
    [InlineData(".jpg", "20200102 - 2.jpg")]
    [InlineData(".mp4", "20200102 - 1 (2).mp4")]
    public async Task Restore_uses_available_archive_names_without_overwriting_occupied_paths(string extension, string expectedName)
    {
        using var fixture = await Fixture.CreateAsync(extension == ".jpg" ? MediaKind.SupportedImage : MediaKind.SupportedVideo, extension: extension);
        await fixture.Service.DeleteAsync(fixture.Id);
        await File.WriteAllTextAsync(fixture.Managed, "occupied path");
        Assert.True((await fixture.Service.RestoreAsync(fixture.Id)).Succeeded);
        var restored = await fixture.FileAsync();
        Assert.Equal(expectedName, Path.GetFileName(restored.CurrentPath));
        Assert.Equal("managed bytes", await File.ReadAllTextAsync(restored.CurrentPath!));
        Assert.Equal("occupied path", await File.ReadAllTextAsync(fixture.Managed));
    }

    [Fact]
    public async Task Missing_managed_copy_is_hidden_without_touching_original_and_restores_as_needing_review()
    {
        using var fixture = await Fixture.CreateAsync();
        File.Delete(fixture.Managed);
        Assert.True((await fixture.Service.DeleteAsync(fixture.Id)).Succeeded);
        Assert.Equal("MissingSource", Assert.Single(await fixture.LogsAsync()).Result);
        Assert.True((await fixture.Service.RestoreAsync(fixture.Id)).Succeeded);
        Assert.Equal(ArchiveFileStatus.NeedsReview, (await fixture.FileAsync()).Status);
        Assert.Equal("original bytes", await File.ReadAllTextAsync(fixture.Original));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_move_or_database_commit_leaves_the_managed_copy_and_status_in_place(bool commitFailure)
    {
        using var fixture = await Fixture.CreateAsync();
        if (commitFailure)
        {
            await using var context = fixture.Context();
            await context.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailLifecycleCommit BEFORE UPDATE OF Result ON OperationLogs WHEN NEW.Result = 'Moved' BEGIN SELECT RAISE(FAIL, 'fixture commit failure'); END;");
        }
        else await File.WriteAllTextAsync(fixture.DeletedRoot, "blocked directory");
        var result = await fixture.Service.DeleteAsync(fixture.Id);
        Assert.False(result.Succeeded);
        Assert.Equal(ArchiveFileStatus.Processed, (await fixture.FileAsync()).Status);
        Assert.Equal(fixture.Managed, (await fixture.FileAsync()).CurrentPath);
        Assert.Equal("managed bytes", await File.ReadAllTextAsync(fixture.Managed));
        Assert.Equal("original bytes", await File.ReadAllTextAsync(fixture.Original));
        Assert.Contains(await fixture.LogsAsync(), log => log.Result == "MoveFailed");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("changed")]
    [InlineData("blocked")]
    public async Task Failed_restore_leaves_deleted_status_and_keeps_remaining_bytes(string scenario)
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.Service.DeleteAsync(fixture.Id);
        var deleted = (await fixture.FileAsync()).CurrentPath!;
        if (scenario == "missing") File.Delete(deleted);
        if (scenario == "changed") await File.WriteAllTextAsync(deleted, "external edit");
        if (scenario == "blocked") { Directory.Delete(Path.GetDirectoryName(fixture.Managed)!); await File.WriteAllTextAsync(Path.GetDirectoryName(fixture.Managed)!, "blocked directory"); }
        Assert.False((await fixture.Service.RestoreAsync(fixture.Id)).Succeeded);
        Assert.Equal(ArchiveFileStatus.Deleted, (await fixture.FileAsync()).Status);
        if (scenario != "missing") Assert.Equal(scenario == "changed" ? "external edit" : "managed bytes", await File.ReadAllTextAsync(deleted));
        Assert.Equal("original bytes", await File.ReadAllTextAsync(fixture.Original));
    }

    [Theory]
    [InlineData("before-move")]
    [InlineData("after-move")]
    [InlineData("both-copies")]
    [InlineData("conflicting-source")]
    [InlineData("conflicting-destination")]
    public async Task Opening_archive_recovers_interrupted_transfers_without_overwriting_conflicts(string scenario)
    {
        using var fixture = await Fixture.CreateAsync();
        var destination = Path.Combine(fixture.DeletedRoot, "fixture.jpg");
        Directory.CreateDirectory(fixture.DeletedRoot);
        var id = Guid.NewGuid();
        var staging = Path.Combine(fixture.DeletedRoot, $".photoarchive-transfer-{id:N}.tmp");
        var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(fixture.Managed)));
        var audit = new ArchiveFileLifecycleAudit(fixture.Id, fixture.Managed, ArchiveFileStatus.Processed, fixture.Managed, destination, hash, staging);
        if (scenario == "before-move") await File.WriteAllTextAsync(staging, "interrupted partial copy");
        if (scenario is not ("before-move" or "conflicting-destination")) File.Move(fixture.Managed, destination);
        if (scenario == "conflicting-destination") await File.WriteAllTextAsync(destination, "external destination");
        if (scenario == "both-copies") File.Copy(destination, fixture.Managed);
        if (scenario == "conflicting-source") await File.WriteAllTextAsync(fixture.Managed, "external edit");
        await using (var context = fixture.Context())
        {
            context.OperationLogs.Add(new OperationLog { Id = id, OperationType = "SoftDelete", SourcePath = fixture.Managed, DestinationPath = destination,
                Result = "Prepared", ErrorMessage = JsonSerializer.Serialize(audit) });
            await context.SaveChangesAsync();
        }
        await new PhotoReviewRepository(fixture.Database).InitializeAsync();
        await new PhotoReviewRepository(fixture.Database).InitializeAsync();
        Assert.Equal(scenario == "conflicting-source" ? "external edit" : "managed bytes", await File.ReadAllTextAsync(fixture.Managed));
        Assert.Equal("original bytes", await File.ReadAllTextAsync(fixture.Original));
        Assert.Equal(scenario == "conflicting-source" ? "RecoveryRequired" : "Recovered", (await fixture.LogsAsync()).Single(log => log.Id == id).Result);
        if (scenario != "conflicting-source") Assert.False(File.Exists(staging));
        if (scenario == "conflicting-source") Assert.False((await fixture.Service.DeleteAsync(fixture.Id)).Succeeded);
    }

    [Fact]
    public async Task Legacy_deleted_record_with_only_an_old_move_log_restores_to_its_previous_managed_path()
    {
        using var fixture = await Fixture.CreateAsync();
        var deleted = Path.Combine(fixture.DeletedRoot, "legacy.jpg");
        Directory.CreateDirectory(fixture.DeletedRoot);
        File.Move(fixture.Managed, deleted);
        await using (var context = fixture.Context())
        {
            var file = await context.ArchiveFiles.SingleAsync(); file.Status = ArchiveFileStatus.Deleted; file.CurrentPath = deleted;
            context.OperationLogs.Add(new OperationLog { OperationType = "SoftDelete", SourcePath = fixture.Managed, DestinationPath = deleted, Result = "Moved" });
            await context.SaveChangesAsync();
        }
        Assert.True((await fixture.Service.RestoreAsync(fixture.Id)).Succeeded);
        Assert.Equal(fixture.Managed, (await fixture.FileAsync()).CurrentPath);
        Assert.Equal(ArchiveFileStatus.NeedsReview, (await fixture.FileAsync()).Status);
    }

    [Fact]
    public async Task Locked_source_rolls_back_the_verified_destination_copy_instead_of_hiding_the_record()
    {
        using var fixture = await Fixture.CreateAsync();
        await using var locked = new FileStream(fixture.Managed, FileMode.Open, FileAccess.Read, FileShare.Read);
        var result = await fixture.Service.DeleteAsync(fixture.Id);
        Assert.False(result.Succeeded);
        Assert.True(File.Exists(fixture.Managed));
        Assert.Equal(ArchiveFileStatus.Processed, (await fixture.FileAsync()).Status);
        Assert.Empty(Directory.GetFiles(fixture.DeletedRoot, "*.jpg", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(fixture.DeletedRoot, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Legacy_move_from_original_never_restores_over_an_original_path()
    {
        using var fixture = await Fixture.CreateAsync();
        Directory.CreateDirectory(fixture.DeletedRoot);
        var deleted = Path.Combine(fixture.DeletedRoot, "legacy.jpg");
        File.Copy(fixture.Managed, deleted);
        await using (var context = fixture.Context())
        {
            var file = await context.ArchiveFiles.SingleAsync(); file.Status = ArchiveFileStatus.Deleted; file.CurrentPath = deleted;
            context.OperationLogs.Add(new OperationLog { OperationType = "SoftDelete", SourcePath = fixture.Original, DestinationPath = deleted, Result = "Moved" });
            await context.SaveChangesAsync();
        }
        Assert.True((await fixture.Service.RestoreAsync(fixture.Id)).Succeeded);
        Assert.NotEqual(fixture.Original, (await fixture.FileAsync()).CurrentPath);
        Assert.Equal("original bytes", await File.ReadAllTextAsync(fixture.Original));
        Assert.Equal(ArchiveFileStatus.NeedsReview, (await fixture.FileAsync()).Status);
    }

    [Fact]
    public async Task Deleted_records_keep_their_lifecycle_status_until_explicit_restore()
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.Service.DeleteAsync(fixture.Id);
        var repository = new PhotoReviewRepository(fixture.Database);
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.CorrectTakenDateAsync(fixture.Id, DateTimeOffset.UtcNow, "fixture"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.MarkDuplicateAsync(fixture.Id, fixture.Id));
        Assert.Equal(ArchiveFileStatus.Deleted, (await fixture.FileAsync()).Status);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"photoarchive-lifecycle-{Guid.NewGuid():N}");
        private string extension = ".jpg";
        public Guid Id { get; } = Guid.NewGuid();
        public string Database => Path.Combine(root, "db", "archive.db");
        public string Original => Path.Combine(root, "original", "fixture" + extension);
        public string Managed => Path.Combine(root, "output", "Photos", "2020-2029", "2020", "20200102 - 1" + extension);
        public string DeletedRoot => Path.Combine(root, "db", "Deleted");
        public ArchiveFileLifecycleService Service => new(Database);
        public PhotoArchiveDbContext Context() => PhotoArchiveDbContextFactory.Create(Database);
        public async Task<ArchiveFile> FileAsync() { await using var context = Context(); return await context.ArchiveFiles.SingleAsync(); }
        public async Task<List<OperationLog>> LogsAsync() { await using var context = Context(); return await context.OperationLogs.ToListAsync(); }
        public async Task SetPathAsync(string? path) { await using var context = Context(); (await context.ArchiveFiles.SingleAsync()).CurrentPath = path; await context.SaveChangesAsync(); }
        public static async Task<Fixture> CreateAsync(MediaKind kind = MediaKind.SupportedImage, ArchiveFileStatus status = ArchiveFileStatus.Processed, string extension = ".jpg")
        {
            var fixture = new Fixture { extension = extension };
            Directory.CreateDirectory(Path.GetDirectoryName(fixture.Original)!);
            Directory.CreateDirectory(Path.GetDirectoryName(fixture.Managed)!);
            await File.WriteAllTextAsync(fixture.Original, "original bytes");
            await File.WriteAllTextAsync(fixture.Managed, "managed bytes");
            await using var context = fixture.Context();
            await context.Database.MigrateAsync();
            context.ArchiveFiles.Add(new ArchiveFile { Id = fixture.Id, OriginalPath = fixture.Original, CurrentPath = fixture.Managed, OriginalFileName = "fixture" + extension,
                Extension = extension, MediaKind = kind, Status = status });
            await context.SaveChangesAsync();
            return fixture;
        }
        public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }
}
