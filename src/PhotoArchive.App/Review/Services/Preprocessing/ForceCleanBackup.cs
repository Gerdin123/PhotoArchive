using Microsoft.Data.Sqlite;
using PhotoArchive.App.Diagnostics;

namespace PhotoArchive.App.Review;

internal sealed class ForceCleanBackup
{
    public static readonly string[] ManagedDirectories = ["Photos", "Duplicates", "Unsupported", "Thumbnails"];

    private readonly IApplicationLogger logger;
    private readonly string logPath;
    private readonly Entry[] entries;

    private ForceCleanBackup(string outputRoot, string databasePath, IApplicationLogger logger)
    {
        this.logger = logger;
        var runId = $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
        var auditRoot = Path.Combine(outputRoot, "Manifests");
        EnsureNoLinks(auditRoot);
        Directory.CreateDirectory(auditRoot);
        logPath = Path.Combine(auditRoot, $"force-clean-{runId}.log");

        var previousOutput = Path.Combine(outputRoot, $".photoarchive-previous-output-{runId}");
        var previousDatabase = Path.Combine(Path.GetDirectoryName(databasePath)!, $".photoarchive-previous-database-{runId}");
        entries =
        [
            .. ManagedDirectories.Select(name => new Entry(Path.Combine(outputRoot, name), previousOutput, IsDirectory: true)),
            .. new[] { databasePath, databasePath + "-wal", databasePath + "-shm", databasePath + "-journal" }
                .Select(path => new Entry(path, previousDatabase, IsDirectory: false))
        ];
    }

    public static ForceCleanBackup Stage(string outputRoot, string databasePath, IApplicationLogger logger)
    {
        SqliteConnection.ClearAllPools();
        var backup = new ForceCleanBackup(outputRoot, databasePath, logger);
        foreach (var entry in backup.entries)
        {
            EnsureNoLinks(entry.ActivePath);
            if (File.Exists(entry.ActivePath) || Directory.Exists(entry.ActivePath))
            {
                backup.Record("Planned", entry.ActivePath, entry.BackupPath);
            }
        }

        try
        {
            foreach (var entry in backup.entries.Where(entry => entry.Exists(entry.ActivePath)))
            {
                Move(entry, entry.ActivePath, entry.BackupPath);
                entry.Staged = true;
                backup.Record("Staged", entry.ActivePath, entry.BackupPath);
            }
        }
        catch (Exception error)
        {
            backup.RestoreAfterFailure(error, preserveFailedOutput: false);
            throw;
        }

        return backup;
    }

    public void Commit()
    {
        foreach (var folder in entries.Select(entry => entry.BackupFolder).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            try
            {
                EnsureNoLinks(folder);
                Record("Removing replaced output", folder, null);
                Directory.Delete(folder, recursive: true);
                Record("Removed replaced output", folder, null);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                logger.Warning(nameof(ForceCleanBackup), $"Could not remove force-clean backup '{folder}': {error.Message}");
            }
        }
    }

    public void RestoreAfterFailure(Exception originalError, bool preserveFailedOutput = true)
    {
        SqliteConnection.ClearAllPools();
        var recoveryErrors = new List<Exception>();
        foreach (var entry in entries.Reverse())
        {
            try
            {
                if (preserveFailedOutput && entry.Exists(entry.ActivePath))
                {
                    var failedPath = Path.Combine(entry.BackupFolder + "-failed", Path.GetFileName(entry.ActivePath));
                    Record("Preserving failed output", entry.ActivePath, failedPath);
                    Move(entry, entry.ActivePath, failedPath);
                }

                if (entry.Staged)
                {
                    Move(entry, entry.BackupPath, entry.ActivePath);
                    Record("Restored", entry.BackupPath, entry.ActivePath);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                recoveryErrors.Add(error);
            }
        }

        if (recoveryErrors.Count != 0)
        {
            throw new AggregateException($"Force-clean recovery needs attention. See '{logPath}'.", [originalError, .. recoveryErrors]);
        }
    }

    private void Record(string result, string source, string? destination)
    {
        File.AppendAllText(logPath, $"{DateTimeOffset.UtcNow:O}\t{result}\t{source}\t{destination}{Environment.NewLine}");
    }

    private static void Move(Entry entry, string source, string destination)
    {
        EnsureNoLinks(source);
        EnsureNoLinks(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (entry.IsDirectory)
        {
            Directory.Move(source, destination);
        }
        else
        {
            File.Move(source, destination);
        }
    }

    private static void EnsureNoLinks(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException($"Force-clean path '{path}' traverses a symbolic link or junction.");
                }
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
            }
        }
    }

    private sealed record Entry(string ActivePath, string BackupFolder, bool IsDirectory)
    {
        public string BackupPath => Path.Combine(BackupFolder, Path.GetFileName(ActivePath));
        public bool Staged { get; set; }
        public bool Exists(string path) => IsDirectory ? Directory.Exists(path) : File.Exists(path);
    }
}
