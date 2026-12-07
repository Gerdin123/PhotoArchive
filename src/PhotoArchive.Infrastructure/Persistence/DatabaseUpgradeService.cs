using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.Core;
using PhotoArchive.Core.Domain;

namespace PhotoArchive.Infrastructure.Persistence;

public sealed class DatabaseUpgradeService
{
    private readonly Func<PhotoArchiveDbContext, CancellationToken, Task> migrate;
    private readonly Func<string, long> availableSpace;

    public DatabaseUpgradeService() : this((context, token) => context.Database.MigrateAsync(token)) { }

    internal DatabaseUpgradeService(Func<PhotoArchiveDbContext, CancellationToken, Task> migrate, Func<string, long>? availableSpace = null)
    {
        this.migrate = migrate;
        this.availableSpace = availableSpace ?? (path => new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace);
    }

    public async Task EnsureReadyAsync(string databasePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(databasePath);
        ApplicationStoragePaths.RequireOutsideInstallation(path);
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var lockPath = path + ".upgrade.lock";
        ApplicationStoragePaths.RejectLinks(lockPath);
        FileStream upgradeLock;
        try { upgradeLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new InvalidOperationException("The database is already being upgraded. Close other PhotoArchive processes and retry.", error); }
        await using var heldLock = upgradeLock;

        var backupDirectory = Path.Combine(directory, "DatabaseBackups", Path.GetFileName(path));
        ApplicationStoragePaths.RejectLinks(backupDirectory);
        CheckRecoveryRecords(backupDirectory, path);
        await using var context = PhotoArchiveDbContextFactory.Create(path, pooling: false);
        var known = context.Database.GetMigrations().ToArray();
        var exists = File.Exists(path) && new FileInfo(path).Length > 0;
        var applied = Array.Empty<string>();
        long snapshotSize = 0;
        if (exists)
        {
            await using var source = PhotoArchiveDbContextFactory.CreateConnection(path, SqliteOpenMode.ReadOnly, pooling: false);
            await source.OpenAsync(cancellationToken);
            await using var command = source.CreateCommand();
            command.CommandText = "SELECT name FROM sqlite_schema WHERE type='table' AND name NOT LIKE 'sqlite_%'";
            var tables = new List<string>();
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                while (await reader.ReadAsync(cancellationToken)) tables.Add(reader.GetString(0));
            if (tables.Contains("__EFMigrationsHistory", StringComparer.Ordinal))
            {
                command.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId";
                var ids = new List<string>();
                await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                    while (await reader.ReadAsync(cancellationToken)) ids.Add(reader.GetString(0));
                applied = ids.ToArray();
            }
            if ((tables.Count > 0 && applied.Length == 0) || applied.Length > known.Length || !applied.SequenceEqual(known.Take(applied.Length)))
                throw new InvalidOperationException("This database has an unsupported schema. Open it with a compatible PhotoArchive version.");
            if (applied.SequenceEqual(known)) return;
            await IntegrityAsync(source, cancellationToken);
            command.CommandText = "PRAGMA page_count";
            var pages = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
            command.CommandText = "PRAGMA page_size";
            snapshotSize = checked(pages * Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)));
        }
        if (applied.SequenceEqual(known)) return;
        if (availableSpace(directory) < checked(snapshotSize * 3 + 8 * 1024 * 1024))
            throw new IOException("There is not enough free space to back up and upgrade this database.");

        Directory.CreateDirectory(backupDirectory);
        var id = Guid.NewGuid();
        var recordPath = Path.Combine(backupDirectory, $"upgrade-{DateTimeOffset.UtcNow:yyyyMMddTHHmmss}-{id:N}.json");
        var backupPath = exists ? Path.ChangeExtension(recordPath, ".db") : null;
        var record = new DatabaseUpgradeRecord(1, id, path, ApplicationVersion.Current, applied, known, backupPath, null, "Prepared", null);
        string? recordHash = null;
        async Task PublishAsync()
        {
            ApplicationStoragePaths.RejectLinks(recordPath);
            if (recordHash is not null && await HashAsync(recordPath, CancellationToken.None) != recordHash)
                throw new IOException("The database upgrade record changed outside this operation.");
            var bytes = JsonSerializer.SerializeToUtf8Bytes(record, new JsonSerializerOptions { WriteIndented = true });
            var temporary = recordPath + ".writing-" + Guid.NewGuid().ToString("N");
            try
            {
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await stream.WriteAsync(bytes, CancellationToken.None);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, recordPath, overwrite: recordHash is not null);
                recordHash = Convert.ToHexString(SHA256.HashData(bytes));
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        await PublishAsync();
        try
        {
            if (backupPath is not null)
            {
                await using (var reservation = new FileStream(backupPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) reservation.Flush(true);
                await using (var source = PhotoArchiveDbContextFactory.CreateConnection(path, SqliteOpenMode.ReadOnly, pooling: false))
                await using (var backup = PhotoArchiveDbContextFactory.CreateConnection(backupPath, SqliteOpenMode.ReadWrite, pooling: false))
                {
                    await source.OpenAsync(cancellationToken);
                    await backup.OpenAsync(cancellationToken);
                    source.BackupDatabase(backup);
                    await IntegrityAsync(backup, cancellationToken);
                    await using var history = backup.CreateCommand();
                    history.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId";
                    var snapshotMigrations = new List<string>();
                    // A valid but empty SQLite file has no history table yet.
                    if (applied.Length > 0)
                    {
                        await using var reader = await history.ExecuteReaderAsync(cancellationToken);
                        while (await reader.ReadAsync(cancellationToken)) snapshotMigrations.Add(reader.GetString(0));
                        if (!snapshotMigrations.SequenceEqual(applied)) throw new InvalidDataException("Database schema changed during backup.");
                    }
                    else
                    {
                        history.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE type='table' AND name NOT LIKE 'sqlite_%'";
                        if (Convert.ToInt64(await history.ExecuteScalarAsync(cancellationToken)) != 0)
                            throw new InvalidDataException("Database schema changed during backup.");
                    }
                }
                await using (var file = new FileStream(backupPath, FileMode.Open, FileAccess.Write, FileShare.None)) file.Flush(true);
                record = record with { BackupSha256 = await HashAsync(backupPath, cancellationToken), Status = "BackedUp" };
                await PublishAsync();
            }
            cancellationToken.ThrowIfCancellationRequested();
            await using var verifiedBackup = backupPath is null ? null : new FileStream(backupPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (verifiedBackup is not null && Convert.ToHexString(await SHA256.HashDataAsync(verifiedBackup, cancellationToken)) != record.BackupSha256)
                throw new InvalidDataException("Database backup verification failed. The database was not upgraded.");
            var operation = new OperationLog { Id = id, OperationType = "DatabaseUpgrade", SourcePath = path,
                DestinationPath = backupPath, Result = "Prepared", ErrorMessage = recordPath };
            // Every versioned PhotoArchive schema has OperationLogs. New databases are audited after creation.
            if (applied.Length > 0)
            {
                context.OperationLogs.Add(operation);
                await context.SaveChangesAsync(cancellationToken);
            }
            await migrate(context, cancellationToken);
            var final = (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).ToArray();
            if (!final.SequenceEqual(known)) throw new InvalidDataException("Database migration did not reach the expected schema.");
            await context.Database.OpenConnectionAsync(cancellationToken);
            await IntegrityAsync((SqliteConnection)context.Database.GetDbConnection(), cancellationToken);
            if (applied.Length == 0) context.OperationLogs.Add(operation);
            context.Entry(operation).Property(row => row.Result).CurrentValue = "Completed";
            await context.SaveChangesAsync(cancellationToken);
            record = record with { Status = "Completed" };
            await PublishAsync();
        }
        catch (Exception error)
        {
            record = record with { Status = "RecoveryRequired", Error = error.Message };
            try { await PublishAsync(); }
            catch (Exception publicationError) when (publicationError is IOException or UnauthorizedAccessException) { /* A non-completed durable record still blocks reopening. */ }
            throw new InvalidOperationException($"Database upgrade recovery is required. Review {backupDirectory}.", error);
        }
    }

    private static void CheckRecoveryRecords(string directory, string databasePath)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var path in Directory.EnumerateFiles(directory, "upgrade-*.json"))
        {
            ApplicationStoragePaths.RejectLinks(path);
            try
            {
                if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("Oversized upgrade record.");
                var record = JsonSerializer.Deserialize<DatabaseUpgradeRecord>(File.ReadAllBytes(path));
                if (record is null || record.SchemaVersion != 1 || record.Id == Guid.Empty || record.Status != "Completed" ||
                    record.AppliedMigrations is null || record.TargetMigrations is null ||
                    !string.Equals(record.DatabasePath, databasePath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    throw new InvalidDataException("Unfinished database upgrade.");
            }
            catch (Exception error) when (error is JsonException or InvalidDataException)
            {
                throw new InvalidOperationException($"Database upgrade recovery is required. Review {directory}.", error);
            }
        }
    }

    private static async Task IntegrityAsync(SqliteConnection connection, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token) || reader.GetString(0) != "ok" || await reader.ReadAsync(token))
            throw new InvalidDataException("Database integrity verification failed.");
    }

    private static async Task<string> HashAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
    }
}

public sealed record DatabaseUpgradeRecord(int SchemaVersion, Guid Id, string DatabasePath, string AppVersion,
    string[] AppliedMigrations, string[] TargetMigrations, string? BackupPath, string? BackupSha256, string Status, string? Error);
