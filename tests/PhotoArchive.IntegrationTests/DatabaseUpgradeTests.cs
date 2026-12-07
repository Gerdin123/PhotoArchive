using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PhotoArchive.Core;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure;
using PhotoArchive.Infrastructure.Persistence;
using PhotoArchive.App.Review;

namespace PhotoArchive.IntegrationTests;

public sealed class DatabaseUpgradeTests : IDisposable
{
    private const string OldMigration = "20260623120000_AddPhotoTitle";
    private readonly string root = Directory.CreateTempSubdirectory("photoarchive-upgrade-").FullName;
    private string Database => Path.Combine(root, "archive.db");
    private string Backups => Path.Combine(root, "DatabaseBackups", "archive.db");
    private string Original => Path.Combine(root, "original.jpg");

    [Fact]
    public async Task Initial_creation_is_audited_and_current_schema_needs_no_backup_or_rewrite()
    {
        var service = new DatabaseUpgradeService();
        await service.EnsureReadyAsync(Database);
        await using (var context = PhotoArchiveDbContextFactory.Create(Database))
        {
            var log = Assert.Single(await context.OperationLogs.ToListAsync());
            Assert.Equal("DatabaseUpgrade", log.OperationType);
            Assert.Equal("Completed", log.Result);
            Assert.Null(log.DestinationPath);
        }
        var record = Record();
        Assert.Equal("Completed", record.Status);
        Assert.Null(record.BackupPath);
        SqliteConnection.ClearAllPools();
        var bytes = await File.ReadAllBytesAsync(Database);
        await service.EnsureReadyAsync(Database);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Database));
        Assert.Single(Directory.GetFiles(Backups, "*.json"));
        Assert.Empty(Directory.GetFiles(Backups, "*.db"));
    }

    [Fact]
    public async Task An_existing_empty_SQLite_database_is_backed_up_before_initialization()
    {
        await using (var connection = PhotoArchiveDbContextFactory.CreateConnection(Database, pooling: false))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "VACUUM";
            await command.ExecuteNonQueryAsync();
        }
        await new DatabaseUpgradeService().EnsureReadyAsync(Database);
        Assert.Equal("Completed", Record().Status);
        Assert.NotNull(Record().BackupPath);
        Assert.Equal(Hash(await File.ReadAllBytesAsync(Record().BackupPath!)), Record().BackupSha256);
    }

    [Fact]
    public async Task Upgrade_preserves_data_tags_corrections_audits_and_a_verified_old_schema_snapshot()
    {
        await CreateOldAsync();
        var original = await File.ReadAllBytesAsync(Original);
        await new DatabaseUpgradeService().EnsureReadyAsync(Database);
        var record = Record();
        Assert.Equal(ApplicationVersion.Current, record.AppVersion);
        Assert.Equal("Completed", record.Status);
        Assert.Equal(Hash(await File.ReadAllBytesAsync(record.BackupPath!)), record.BackupSha256);
        await using (var backup = PhotoArchiveDbContextFactory.CreateConnection(record.BackupPath!, SqliteOpenMode.ReadOnly, pooling: false))
        {
            await backup.OpenAsync();
            await using var query = backup.CreateCommand();
            query.CommandText = "SELECT MAX(MigrationId) FROM __EFMigrationsHistory";
            Assert.Equal(OldMigration, await query.ExecuteScalarAsync());
            query.CommandText = "SELECT Title FROM PhotoMetadata";
            Assert.Equal("Saved fixture title", await query.ExecuteScalarAsync());
            query.CommandText = "PRAGMA integrity_check";
            Assert.Equal("ok", await query.ExecuteScalarAsync());
        }
        await using var context = PhotoArchiveDbContextFactory.Create(Database);
        var metadata = await context.PhotoMetadata.SingleAsync();
        Assert.Equal("Saved fixture title", metadata.Title);
        Assert.Equal(new DateTimeOffset(2007, 4, 14, 12, 0, 0, TimeSpan.FromHours(2)).UtcTicks, metadata.TakenDateUtcTicks);
        Assert.Single(await context.PhotoTags.ToListAsync());
        Assert.Single(await context.ManualCorrections.ToListAsync());
        Assert.Single(await context.OperationLogs.Where(row => row.OperationType == "FixtureAudit").ToListAsync());
        var audit = Assert.Single(await context.OperationLogs.Where(row => row.OperationType == "DatabaseUpgrade").ToListAsync());
        Assert.Equal("Completed", audit.Result);
        Assert.Equal(record.BackupPath, audit.DestinationPath);
        Assert.Equal(original, await File.ReadAllBytesAsync(Original));
        Assert.Equal(context.Database.GetMigrations().Count(), (await context.Database.GetAppliedMigrationsAsync()).Count());
    }

    [Fact]
    public async Task Online_snapshot_includes_committed_rows_still_in_the_WAL()
    {
        await CreateOldAsync();
        await using var writer = PhotoArchiveDbContextFactory.CreateConnection(Database, pooling: false);
        await writer.OpenAsync();
        await using var command = writer.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; UPDATE PhotoMetadata SET Title='Committed WAL title';";
        await command.ExecuteNonQueryAsync();
        Assert.True(new FileInfo(Database + "-wal").Length > 0);
        await new DatabaseUpgradeService().EnsureReadyAsync(Database);
        await using var snapshot = PhotoArchiveDbContextFactory.CreateConnection(Record().BackupPath!, SqliteOpenMode.ReadOnly, pooling: false);
        await snapshot.OpenAsync();
        await using var query = snapshot.CreateCommand();
        query.CommandText = "SELECT Title FROM PhotoMetadata";
        Assert.Equal("Committed WAL title", await query.ExecuteScalarAsync());
    }

    [Theory]
    [InlineData("future")]
    [InlineData("gap")]
    [InlineData("unversioned")]
    public async Task Incompatible_schemas_are_refused_without_rewriting_the_database(string scenario)
    {
        await CreateOldAsync();
        await using (var context = PhotoArchiveDbContextFactory.Create(Database))
        {
            var sql = scenario switch
            {
                "future" => "INSERT INTO __EFMigrationsHistory VALUES ('20990101000000_Future', '99.0.0')",
                "gap" => "DELETE FROM __EFMigrationsHistory WHERE MigrationId='20260622170000_AddThumbnailState'",
                _ => "DROP TABLE __EFMigrationsHistory"
            };
            await context.Database.ExecuteSqlRawAsync(sql);
        }
        SqliteConnection.ClearAllPools();
        var bytes = await File.ReadAllBytesAsync(Database);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new DatabaseUpgradeService().EnsureReadyAsync(Database));
        Assert.Contains("unsupported schema", error.Message);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Database));
        Assert.False(Directory.Exists(Backups));
    }

    [Fact]
    public async Task Corrupt_database_is_preserved_and_never_sent_to_the_migrator()
    {
        var bytes = "not a SQLite database"u8.ToArray();
        await File.WriteAllBytesAsync(Database, bytes);
        var called = false;
        await Assert.ThrowsAnyAsync<Exception>(() => new DatabaseUpgradeService((_, _) => { called = true; return Task.CompletedTask; }).EnsureReadyAsync(Database));
        Assert.False(called);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Database));
        Assert.False(Directory.Exists(Backups));
    }

    [Theory]
    [InlineData(PreprocessorEngine.RustCli)]
    [InlineData(PreprocessorEngine.CSharpCli)]
    [InlineData(PreprocessorEngine.CSharpInProcess)]
    public async Task Setup_rejects_an_incompatible_database_before_any_engine_can_copy_files(PreprocessorEngine engine)
    {
        await CreateOldAsync();
        await using (var context = PhotoArchiveDbContextFactory.Create(Database, pooling: false))
            await context.Database.ExecuteSqlRawAsync("INSERT INTO __EFMigrationsHistory VALUES ('20990101000000_Future', '99.0.0')");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "must-not-be-created");
        Directory.CreateDirectory(input);
        File.Copy(Original, Path.Combine(input, "original.jpg"));
        var before = await File.ReadAllBytesAsync(Database);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new DirectorySetupService().OpenOrPreprocessAsync(input, output, Database, preprocessorEngine: engine));
        Assert.Contains("unsupported schema", error.Message);
        Assert.False(Directory.Exists(output));
        Assert.Equal(before, await File.ReadAllBytesAsync(Database));
        Assert.Equal("generated original fixture", await File.ReadAllTextAsync(Path.Combine(input, "original.jpg")));
    }

    [Fact]
    public async Task Insufficient_space_refuses_migration_and_leaves_existing_bytes_unchanged()
    {
        await CreateOldAsync();
        var before = await File.ReadAllBytesAsync(Database);
        var called = false;
        var service = new DatabaseUpgradeService((_, _) => { called = true; return Task.CompletedTask; }, _ => 0);
        var error = await Assert.ThrowsAsync<IOException>(() => service.EnsureReadyAsync(Database));
        Assert.Contains("free space", error.Message);
        Assert.False(called);
        Assert.Equal(before, await File.ReadAllBytesAsync(Database));
        Assert.False(Directory.Exists(Backups));
    }

    [Fact]
    public async Task Occupied_backup_path_is_preserved_before_any_migration()
    {
        await CreateOldAsync();
        var occupied = Path.Combine(root, "DatabaseBackups");
        await File.WriteAllTextAsync(occupied, "preserve this file");
        var before = await File.ReadAllBytesAsync(Database);
        await Assert.ThrowsAsync<IOException>(() => new DatabaseUpgradeService().EnsureReadyAsync(Database));
        Assert.Equal("preserve this file", await File.ReadAllTextAsync(occupied));
        Assert.Equal(before, await File.ReadAllBytesAsync(Database));
    }

    [Fact]
    public async Task Schema_changed_by_a_noncooperating_writer_during_backup_is_not_migrated()
    {
        await CreateOldAsync();
        var migrated = false;
        var service = new DatabaseUpgradeService((_, _) => { migrated = true; return Task.CompletedTask; }, _ =>
        {
            using var connection = PhotoArchiveDbContextFactory.CreateConnection(Database, pooling: false);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO __EFMigrationsHistory VALUES ('20990101000000_Future', '99.0.0')";
            command.ExecuteNonQuery();
            return long.MaxValue;
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnsureReadyAsync(Database));
        Assert.False(migrated);
        Assert.Equal("RecoveryRequired", Record().Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_or_interrupted_upgrade_keeps_backup_and_blocks_reopening_even_if_schema_reached_target(bool applyBeforeFailure)
    {
        await CreateOldAsync();
        var service = new DatabaseUpgradeService(async (context, token) =>
        {
            if (applyBeforeFailure) await context.Database.MigrateAsync(token);
            throw new IOException("Simulated interrupted upgrade");
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnsureReadyAsync(Database));
        var record = Record();
        Assert.Equal("RecoveryRequired", record.Status);
        Assert.Equal(Hash(await File.ReadAllBytesAsync(record.BackupPath!)), record.BackupSha256);
        var beforeRetry = await File.ReadAllBytesAsync(Database);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new DatabaseUpgradeService().EnsureReadyAsync(Database));
        Assert.Contains("recovery is required", error.Message);
        Assert.Equal(beforeRetry, await File.ReadAllBytesAsync(Database));
        await using var context = PhotoArchiveDbContextFactory.Create(Database);
        Assert.Equal("Saved fixture title", await TitleAsync(context));
    }

    [Fact]
    public async Task Failed_initial_creation_is_also_blocked_until_recovery_is_explicit()
    {
        var service = new DatabaseUpgradeService((_, _) => throw new IOException("Simulated new database interruption"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnsureReadyAsync(Database));
        Assert.Null(Record().BackupPath);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new DatabaseUpgradeService().EnsureReadyAsync(Database));
        Assert.Contains("recovery is required", error.Message);
    }

    [Fact]
    public async Task Another_process_cannot_upgrade_while_the_exclusive_lock_is_held()
    {
        await CreateOldAsync();
        using var held = new FileStream(Database + ".upgrade.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var before = await File.ReadAllBytesAsync(Database);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new DatabaseUpgradeService().EnsureReadyAsync(Database));
        Assert.Contains("already being upgraded", error.Message);
        Assert.Equal(before, await File.ReadAllBytesAsync(Database));
    }

    [Fact]
    public async Task Cancelled_request_does_not_create_database_or_backup_files()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DatabaseUpgradeService().EnsureReadyAsync(Database, cancellation.Token));
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Theory]
    [InlineData("{interrupted")]
    [InlineData("{}")]
    public async Task Corrupt_or_incomplete_recovery_records_block_opening_without_changing_the_database(string contents)
    {
        await CreateOldAsync();
        Directory.CreateDirectory(Backups);
        var record = Path.Combine(Backups, "upgrade-interrupted.json");
        await File.WriteAllTextAsync(record, contents);
        var before = await File.ReadAllBytesAsync(Database);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new DatabaseUpgradeService().EnsureReadyAsync(Database));
        Assert.Equal(before, await File.ReadAllBytesAsync(Database));
        Assert.Equal(contents, await File.ReadAllTextAsync(record));
    }

    [Fact]
    public async Task Audit_failure_after_schema_changes_retains_backup_and_blocks_reopening()
    {
        await CreateOldAsync();
        await using (var context = PhotoArchiveDbContextFactory.Create(Database, pooling: false))
            await context.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailUpgradeAudit BEFORE UPDATE OF Result ON OperationLogs WHEN NEW.OperationType='DatabaseUpgrade' AND NEW.Result='Completed' BEGIN SELECT RAISE(FAIL, 'fixture audit failure'); END;");
        await Assert.ThrowsAsync<InvalidOperationException>(() => new DatabaseUpgradeService().EnsureReadyAsync(Database));
        var record = Record();
        Assert.Equal("RecoveryRequired", record.Status);
        Assert.Equal(Hash(await File.ReadAllBytesAsync(record.BackupPath!)), record.BackupSha256);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new DatabaseUpgradeService().EnsureReadyAsync(Database));
    }

    [Fact]
    public async Task Explicit_recovery_to_a_new_path_preserves_the_failed_database_and_original_backup()
    {
        await CreateOldAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new DatabaseUpgradeService((_, _) => throw new IOException("fixture interruption")).EnsureReadyAsync(Database));
        var record = Record();
        var failed = await File.ReadAllBytesAsync(Database);
        var backup = await File.ReadAllBytesAsync(record.BackupPath!);
        Assert.Equal(Hash(backup), record.BackupSha256);
        var recovered = Path.Combine(root, "recovery", "archive.db");
        Directory.CreateDirectory(Path.GetDirectoryName(recovered)!);
        File.Copy(record.BackupPath!, recovered);
        await new DatabaseUpgradeService().EnsureReadyAsync(recovered);
        await using (var context = PhotoArchiveDbContextFactory.Create(recovered, pooling: false))
            Assert.Equal("Saved fixture title", (await context.PhotoMetadata.SingleAsync()).Title);
        Assert.Equal(failed, await File.ReadAllBytesAsync(Database));
        Assert.Equal(backup, await File.ReadAllBytesAsync(record.BackupPath!));
        Assert.Equal("RecoveryRequired", Record().Status);
    }

    private DatabaseUpgradeRecord Record() => JsonSerializer.Deserialize<DatabaseUpgradeRecord>(File.ReadAllBytes(Assert.Single(Directory.GetFiles(Backups, "*.json"))))!;
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static async Task<string?> TitleAsync(PhotoArchiveDbContext context)
    {
        await using var command = context.Database.GetDbConnection().CreateCommand();
        await context.Database.OpenConnectionAsync();
        command.CommandText = "SELECT Title FROM PhotoMetadata";
        return (string?)await command.ExecuteScalarAsync();
    }

    private async Task CreateOldAsync()
    {
        await File.WriteAllBytesAsync(Original, "generated original fixture"u8.ToArray());
        await using (var context = PhotoArchiveDbContextFactory.Create(Database))
        {
            await context.GetService<IMigrator>().MigrateAsync(OldMigration);
            var file = new ArchiveFile { OriginalPath = Original, OriginalFileName = "original.jpg", Extension = ".jpg" };
            var tag = new Tag { Name = "Fixture family", Type = TagType.Person };
            context.ArchiveFiles.Add(file);
            context.Tags.Add(tag);
            context.PhotoTags.Add(new PhotoTag { ArchiveFileId = file.Id, TagId = tag.Id });
            context.ManualCorrections.Add(new ManualCorrection { ArchiveFileId = file.Id, FieldName = "Title", NewValue = "Saved fixture title", Reason = "Fixture correction" });
            context.OperationLogs.Add(new OperationLog { OperationType = "FixtureAudit", SourcePath = Original, Result = "Preserved" });
            await context.SaveChangesAsync();
            // Seed through the historical columns; the current EF model includes the as-yet-unapplied date index.
            await context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO PhotoMetadata (ArchiveFileId, Title, InferredTakenDate, DateConfidence) VALUES ({file.Id}, {"Saved fixture title"}, {new DateTimeOffset(2007, 4, 14, 12, 0, 0, TimeSpan.FromHours(2))}, {"Medium"})");
        }
        SqliteConnection.ClearAllPools();
    }

    public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
}
