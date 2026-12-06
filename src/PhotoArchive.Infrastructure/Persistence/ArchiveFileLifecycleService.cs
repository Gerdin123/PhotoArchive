using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.Core.Domain;

namespace PhotoArchive.Infrastructure.Persistence;

public sealed record ArchiveFileMutationResult(bool Succeeded, bool Changed, string Message);
public sealed record ArchiveFileLifecycleAudit(Guid FileId, string? PreviousPath, ArchiveFileStatus PreviousStatus,
    string? Source, string? Destination, string? Sha256, string? StagingPath, string? Note = null);

/// <summary>Reversible managed-file transfers. A Prepared operation is durable before any file changes.</summary>
public sealed class ArchiveFileLifecycleService(string databasePath)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly string databasePath = Path.GetFullPath(databasePath);
    private string ArchiveDirectory => Path.GetDirectoryName(databasePath)!;
    private string DeletedDirectory => Path.Combine(ArchiveDirectory, "Deleted");

    public Task<ArchiveFileMutationResult> DeleteAsync(Guid fileId, CancellationToken cancellationToken = default) => RunAsync(fileId, restore: false, cancellationToken);
    public Task<ArchiveFileMutationResult> RestoreAsync(Guid fileId, CancellationToken cancellationToken = default) => RunAsync(fileId, restore: true, cancellationToken);

    public async Task RecoverPendingAsync(CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        try { await RecoverCoreAsync(cancellationToken); }
        finally { Gate.Release(); }
    }

    private async Task<ArchiveFileMutationResult> RunAsync(Guid fileId, bool restore, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            await RecoverCoreAsync(cancellationToken);
            await using var context = PhotoArchiveDbContextFactory.Create(databasePath);
            var file = await context.ArchiveFiles.FindAsync([fileId], cancellationToken);
            if (file is null) return new(false, false, "File was not found.");
            if (restore != (file.Status == ArchiveFileStatus.Deleted)) return new(true, false, restore ? "Already restored." : "Already deleted.");
            var unresolved = await context.OperationLogs.Where(log => (log.OperationType == "SoftDelete" || log.OperationType == "Restore") && log.Result == "RecoveryRequired")
                .Select(log => log.ErrorMessage).ToListAsync(cancellationToken);
            if (unresolved.Any(json => TryReadAudit(json)?.FileId == fileId))
                return new(false, false, "Resolve the previous file recovery before changing this record.");

            ArchiveFileLifecycleAudit audit;
            var previousStatus = file.Status;
            string? source = null, destination = null;
            string? expectedRestoreHash = null;
            string result;
            string message;
            ArchiveFileStatus finalStatus;
            string? finalPath;
            if (!restore)
            {
                var managed = IsSafeManagedCopy(file);
                if (!managed || !File.Exists(file.CurrentPath))
                {
                    result = managed ? "MissingSource" : "NoManagedCopy";
                    message = managed ? "Deleted. The managed copy was missing; no file moved." : "Deleted. No managed copy moved; the original stayed in place.";
                    audit = new(fileId, file.CurrentPath, previousStatus, null, null, null, null, result);
                    return await RecordOnlyAsync(context, file, audit, "SoftDelete", result, ArchiveFileStatus.Deleted, file.CurrentPath, message, cancellationToken);
                }
                source = Path.GetFullPath(file.CurrentPath!);
                destination = ChooseAvailable(BuildDeletedPath(source), file, previousStatus, forRestore: false);
                result = "Moved"; message = "Deleted."; finalStatus = ArchiveFileStatus.Deleted; finalPath = destination;
            }
            else
            {
                var previous = await FindDeletionAsync(context, file, cancellationToken);
                expectedRestoreHash = previous?.Sha256;
                finalStatus = previous?.PreviousStatus is { } status && status != ArchiveFileStatus.Deleted ? status : ArchiveFileStatus.NeedsReview;
                if (previous?.Source is null && previous is not null)
                {
                    finalPath = previous.PreviousPath;
                    if (previous.Note == "MissingSource") finalStatus = ArchiveFileStatus.NeedsReview;
                    audit = new(fileId, file.CurrentPath, previousStatus, null, null, null, null, "Restored without a file move");
                    return await RecordOnlyAsync(context, file, audit, "Restore", "Recorded", finalStatus, finalPath, "Restored.", cancellationToken);
                }
                if (file.CurrentPath is null || !IsChild(file.CurrentPath, DeletedDirectory))
                {
                    audit = new(fileId, file.CurrentPath, previousStatus, null, null, null, null, "Legacy hidden record; no file moved");
                    return await RecordOnlyAsync(context, file, audit, "Restore", "Recorded", ArchiveFileStatus.NeedsReview, file.CurrentPath, "Restored. Review this legacy record.", cancellationToken);
                }
                source = Path.GetFullPath(file.CurrentPath);
                ValidatePath(source);
                if (!File.Exists(source)) return await FailureAsync(context, file, "Restore", source, null, "Deleted copy was not found. The record remains deleted.", cancellationToken);
                var expected = previous?.PreviousPath;
                if (string.IsNullOrWhiteSpace(expected) || SamePath(expected, file.OriginalPath) || IsChild(expected, DeletedDirectory))
                    expected = BuildLegacyRestorePath(file, source);
                destination = ChooseAvailable(expected, file, finalStatus, forRestore: true);
                result = "Moved"; message = "Restored."; finalPath = destination;
            }
            ValidatePath(source);
            ValidatePath(destination);
            if (SamePath(source, file.OriginalPath) || SamePath(destination, file.OriginalPath))
                return new(false, false, "Original files cannot be moved by review actions.");
            var hash = await HashAsync(source, cancellationToken);
            if (restore && expectedRestoreHash is not null && hash != expectedRestoreHash)
                return await FailureAsync(context, file, "Restore", source, destination, "Deleted copy changed. The record remains deleted; review the operation log.", cancellationToken);
            var id = Guid.NewGuid();
            var staging = Path.Combine(Path.GetDirectoryName(destination)!, $".photoarchive-transfer-{id:N}.tmp");
            audit = new(fileId, file.CurrentPath, previousStatus, source, destination, hash, staging);
            var log = new OperationLog { Id = id, OperationType = restore ? "Restore" : "SoftDelete", SourcePath = source,
                DestinationPath = destination, Result = "Prepared", ErrorMessage = JsonSerializer.Serialize(audit) };
            context.OperationLogs.Add(log);
            await context.SaveChangesAsync(cancellationToken);
            try
            {
                await TransferAsync(source, destination, staging, hash, cancellationToken);
                file.Status = finalStatus;
                file.CurrentPath = finalPath;
                file.UpdatedAtUtc = DateTimeOffset.UtcNow;
                context.Entry(log).Property(row => row.Result).CurrentValue = result;
                await context.SaveChangesAsync(CancellationToken.None);
                return new(true, true, message);
            }
            catch (Exception exception) when (IsFileFailure(exception) || exception is DbUpdateException or OperationCanceledException)
            {
                context.ChangeTracker.Clear();
                var failure = "MoveFailed";
                try { await RollBackAsync(audit); }
                catch (Exception recovery) when (IsFileFailure(recovery)) { failure = "RecoveryRequired"; exception = new AggregateException(exception, recovery); }
                var savedLog = await context.OperationLogs.FindAsync([id], CancellationToken.None);
                context.Entry(savedLog!).Property(row => row.Result).CurrentValue = failure;
                if (failure == "RecoveryRequired" && !restore)
                    (await context.ArchiveFiles.FindAsync([fileId], CancellationToken.None))!.Status = ArchiveFileStatus.NeedsReview;
                context.OperationLogs.Add(new OperationLog { OperationType = log.OperationType + "Failure", SourcePath = source, DestinationPath = destination, Result = failure, ErrorMessage = exception.Message });
                await context.SaveChangesAsync(CancellationToken.None);
                cancellationToken.ThrowIfCancellationRequested();
                return new(false, false, restore ? "The deleted copy could not be restored. Review the operation log." : "The managed copy could not be moved. No file was deleted.");
            }
        }
        catch (Exception exception) when (IsFileFailure(exception))
        {
            await using var failureContext = PhotoArchiveDbContextFactory.Create(databasePath);
            failureContext.OperationLogs.Add(new OperationLog { OperationType = restore ? "RestoreFailure" : "SoftDeleteFailure", SourcePath = $"file:{fileId}",
                Result = "MoveFailed", ErrorMessage = exception.Message });
            await failureContext.SaveChangesAsync(CancellationToken.None);
            return new(false, false, restore ? "The deleted copy could not be restored. Review the operation log." : "The managed copy could not be moved. No file was deleted.");
        }
        finally { Gate.Release(); }
    }

    private static async Task<ArchiveFileMutationResult> RecordOnlyAsync(PhotoArchiveDbContext context, ArchiveFile file, ArchiveFileLifecycleAudit audit,
        string operation, string result, ArchiveFileStatus status, string? path, string message, CancellationToken cancellationToken)
    {
        file.Status = status; file.CurrentPath = path; file.UpdatedAtUtc = DateTimeOffset.UtcNow;
        context.OperationLogs.Add(new OperationLog { OperationType = operation, SourcePath = audit.PreviousPath ?? file.OriginalPath,
            DestinationPath = path, Result = result, ErrorMessage = JsonSerializer.Serialize(audit) });
        await context.SaveChangesAsync(cancellationToken);
        return new(true, true, message);
    }

    private static async Task<ArchiveFileMutationResult> FailureAsync(PhotoArchiveDbContext context, ArchiveFile file, string operation, string source,
        string? destination, string message, CancellationToken cancellationToken)
    {
        context.OperationLogs.Add(new OperationLog { OperationType = operation + "Failure", SourcePath = source, DestinationPath = destination, Result = "MoveFailed", ErrorMessage = message });
        await context.SaveChangesAsync(cancellationToken);
        return new(false, false, message);
    }

    private static async Task<ArchiveFileLifecycleAudit?> FindDeletionAsync(PhotoArchiveDbContext context, ArchiveFile file, CancellationToken cancellationToken)
    {
        var logs = await context.OperationLogs.Where(log => log.OperationType == "SoftDelete" && log.Result != "Prepared" && log.Result != "MoveFailed" && log.Result != "RecoveryRequired"
            && (log.DestinationPath == file.CurrentPath || log.SourcePath == file.CurrentPath || log.SourcePath == file.OriginalPath)).ToListAsync(cancellationToken);
        foreach (var log in logs.OrderByDescending(log => log.CreatedAtUtc).ThenByDescending(log => log.Id))
        {
            var audit = TryReadAudit(log.ErrorMessage);
            if (audit?.FileId == file.Id) return audit;
            if (audit is null && log.Result == "Moved" && log.DestinationPath == file.CurrentPath)
                return new(file.Id, log.SourcePath, ArchiveFileStatus.NeedsReview, log.SourcePath, log.DestinationPath, null, null, "Legacy deletion");
        }
        return null;
    }

    private async Task RecoverCoreAsync(CancellationToken cancellationToken)
    {
        await using var context = PhotoArchiveDbContextFactory.Create(databasePath);
        var pending = await context.OperationLogs.Where(log => (log.OperationType == "SoftDelete" || log.OperationType == "Restore") && log.Result == "Prepared").ToListAsync(cancellationToken);
        foreach (var log in pending)
        {
            try
            {
                var audit = TryReadAudit(log.ErrorMessage) ?? throw new InvalidDataException("File recovery audit is invalid.");
                var file = await context.ArchiveFiles.FindAsync([audit.FileId], cancellationToken) ?? throw new InvalidDataException("File recovery record is missing.");
                if (audit.Source is null || audit.Destination is null || audit.StagingPath is null || audit.Sha256 is null
                    || SamePath(audit.Source, file.OriginalPath) || SamePath(audit.Destination, file.OriginalPath)
                    || !SamePath(audit.PreviousPath!, file.CurrentPath!)
                    || !(log.OperationType == "SoftDelete" ? IsChild(audit.Destination, DeletedDirectory) : IsChild(audit.Source, DeletedDirectory))
                    || !SamePath(log.SourcePath, audit.Source) || !SamePath(log.DestinationPath!, audit.Destination)
                    || !SamePath(audit.StagingPath, Path.Combine(Path.GetDirectoryName(audit.Destination)!, $".photoarchive-transfer-{log.Id:N}.tmp")))
                    throw new InvalidDataException("File recovery paths no longer match the managed record.");
                await RollBackAsync(audit);
                context.Entry(log).Property(row => row.Result).CurrentValue = "Recovered";
            }
            catch (Exception exception) when (IsFileFailure(exception) || exception is JsonException)
            {
                context.Entry(log).Property(row => row.Result).CurrentValue = "RecoveryRequired";
                context.OperationLogs.Add(new OperationLog { OperationType = "FileRecoveryFailure", SourcePath = log.SourcePath, DestinationPath = log.DestinationPath, Result = "RecoveryRequired", ErrorMessage = exception.Message });
            }
        }
        await context.SaveChangesAsync(cancellationToken);
    }

    private static async Task RollBackAsync(ArchiveFileLifecycleAudit audit)
    {
        ValidatePath(audit.Source!); ValidatePath(audit.Destination!);
        var sourceExists = File.Exists(audit.Source);
        var destinationExists = File.Exists(audit.Destination);
        if (sourceExists && await HashAsync(audit.Source!, CancellationToken.None) != audit.Sha256)
            throw new IOException("File recovery found a conflicting source; both paths were preserved.");
        if (!sourceExists && destinationExists && await HashAsync(audit.Destination!, CancellationToken.None) != audit.Sha256)
            throw new IOException("File recovery found a conflicting destination; both paths were preserved.");
        if (!sourceExists && !destinationExists) throw new IOException("File recovery could not locate the managed copy.");
        if (!sourceExists)
        {
            var recoveryStage = Path.Combine(Path.GetDirectoryName(audit.Source!)!, Path.GetFileName(audit.StagingPath!) + ".recovery");
            await TransferAsync(audit.Destination!, audit.Source!, recoveryStage, audit.Sha256!, CancellationToken.None);
        }
        else if (destinationExists && await HashAsync(audit.Destination!, CancellationToken.None) == audit.Sha256) File.Delete(audit.Destination!);
        if (audit.StagingPath is not null && File.Exists(audit.StagingPath)) File.Delete(audit.StagingPath);
    }

    private static async Task TransferAsync(string source, string destination, string staging, string expectedHash, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidatePath(source); ValidatePath(destination); ValidatePath(staging);
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("Destination is occupied.");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var length = new FileInfo(source).Length;
        if (new DriveInfo(Path.GetPathRoot(destination)!).AvailableFreeSpace < length) throw new IOException("Not enough space to transfer the managed copy.");
        await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, FileOptions.Asynchronous))
        await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
        { await input.CopyToAsync(output, cancellationToken); output.Flush(flushToDisk: true); }
        if (await HashAsync(staging, cancellationToken) != expectedHash || await HashAsync(source, cancellationToken) != expectedHash)
            throw new IOException("Managed transfer hash verification failed.");
        File.Move(staging, destination, overwrite: false);
        // Keep the published copy protected from writes/replacement until deleting the verified source entry.
        await using var verified = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (Convert.ToHexString(await SHA256.HashDataAsync(verified, CancellationToken.None)) != expectedHash
            || await HashAsync(source, CancellationToken.None) != expectedHash) throw new IOException("Transferred file hash verification failed.");
        File.Delete(source);
    }

    private static bool IsSafeManagedCopy(ArchiveFile file)
    {
        if (string.IsNullOrWhiteSpace(file.CurrentPath) || SamePath(file.CurrentPath, file.OriginalPath)) return false;
        try { ValidatePath(file.CurrentPath); ValidatePath(file.OriginalPath); return true; }
        catch (Exception exception) when (IsFileFailure(exception)) { return false; }
    }
    private string BuildDeletedPath(string source)
    {
        for (var directory = Path.GetDirectoryName(source); directory is not null; directory = Path.GetDirectoryName(directory))
            if (new[] { "Photos", "Duplicates", "Unsupported" }.Contains(Path.GetFileName(directory), StringComparer.OrdinalIgnoreCase))
                return Path.Combine(DeletedDirectory, Path.GetRelativePath(Path.GetDirectoryName(directory)!, source));
        return Path.Combine(DeletedDirectory, Path.GetFileName(source));
    }
    private string BuildLegacyRestorePath(ArchiveFile file, string source)
    {
        var relative = Path.GetRelativePath(DeletedDirectory, source);
        if (relative.Split(Path.DirectorySeparatorChar).FirstOrDefault() is "Photos" or "Duplicates" or "Unsupported") return Path.Combine(ArchiveDirectory, relative);
        return Path.Combine(ArchiveDirectory, file.MediaKind == MediaKind.Unsupported ? "Unsupported" : "Photos", "UnknownDate", file.OriginalFileName);
    }
    private static string ChooseAvailable(string path, ArchiveFile file, ArchiveFileStatus status, bool forRestore)
    {
        for (var ordinal = 1; ordinal < int.MaxValue; ordinal++)
        {
            var candidate = ArchiveRestoreNaming.Candidate(path, forRestore ? file.MediaKind : MediaKind.Unsupported, status, ordinal);
            if (!File.Exists(candidate) && !Directory.Exists(candidate) && !SamePath(candidate, file.OriginalPath)
                && (!forRestore || ordinal == 1 || !File.Exists(Metadata.XmpSidecarMetadataWriter.GetSidecarPath(candidate)))) return candidate;
        }
        throw new IOException("No available archive filename was found.");
    }
    private static ArchiveFileLifecycleAudit? TryReadAudit(string? json)
    {
        try { return json is null ? null : JsonSerializer.Deserialize<ArchiveFileLifecycleAudit>(json); }
        catch (JsonException) { return null; }
    }
    private static bool IsFileFailure(Exception exception) => exception is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException;
    private static bool SamePath(string left, string right) => string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static bool IsChild(string path, string root)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return !Path.IsPathRooted(relative) && relative is not ("." or "..") && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
    private static void ValidatePath(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("Review file paths must be absolute.");
        if (OperatingSystem.IsWindows() && path[Path.GetPathRoot(path)!.Length..].Split(Path.DirectorySeparatorChar).Any(segment => segment.EndsWith('.') || segment.EndsWith(' ') || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException("Review file paths must not contain ambiguous Windows segments.");
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            try { if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Review file paths must not traverse symbolic links or junctions."); }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { }
    }
    private static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    { await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); return Convert.ToHexString(await SHA256.HashDataAsync(input, cancellationToken)); }
}
