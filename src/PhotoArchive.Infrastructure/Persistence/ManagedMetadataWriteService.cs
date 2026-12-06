using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;
using PhotoArchive.Infrastructure.Metadata;

namespace PhotoArchive.Infrastructure.Persistence;

public enum MetadataWriteMode { XmpSidecar, EmbeddedJpeg }

/// <summary>Backs up and stages edits before publication. Prepared audit rows also drive interrupted-write recovery.</summary>
public sealed class ManagedMetadataWriteService(string databasePath, IMetadataWriter? embeddedWriter = null, Func<string, long>? availableSpace = null)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly string databasePath = Path.GetFullPath(databasePath);
    private readonly IMetadataWriter embeddedWriter = embeddedWriter ?? new ExifToolJpegMetadataWriter();
    private string BackupRoot => Path.Combine(Path.GetDirectoryName(databasePath)!, "MetadataBackups");

    public async Task WriteAsync(Guid fileId, MetadataWriteMode mode, bool confirmed = false, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (mode == MetadataWriteMode.EmbeddedJpeg && !confirmed)
            throw new InvalidOperationException("Confirm the embedded JPEG write before continuing.");
        await Gate.WaitAsync(cancellationToken);
        try
        {
            await RecoverPendingCoreAsync(cancellationToken);
            await WriteCoreAsync(fileId, mode, cancellationToken);
        }
        finally { Gate.Release(); }
    }

    public async Task RecoverPendingAsync(CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        try { await RecoverPendingCoreAsync(cancellationToken); }
        finally { Gate.Release(); }
    }

    private async Task WriteCoreAsync(Guid fileId, MetadataWriteMode mode, CancellationToken cancellationToken)
    {
        await using var context = PhotoArchiveDbContextFactory.Create(databasePath);
        var file = await context.ArchiveFiles.SingleAsync(file => file.Id == fileId, cancellationToken);
        var managed = ValidateManaged(file, mode);
        if (await context.OperationLogs.AnyAsync(row => row.SourcePath == managed && row.Result == "RecoveryRequired", cancellationToken))
            throw new InvalidOperationException("Resolve the previous metadata recovery before writing this managed copy again.");
        var destination = mode == MetadataWriteMode.EmbeddedJpeg ? managed : XmpSidecarMetadataWriter.GetSidecarPath(managed);
        ValidatePath(destination);
        if (SamePath(destination, file.OriginalPath)) throw new InvalidOperationException("Metadata write-back requires a managed archive copy.");
        var metadata = await context.PhotoMetadata.SingleOrDefaultAsync(row => row.ArchiveFileId == fileId, cancellationToken);
        var tags = await (from link in context.PhotoTags join tag in context.Tags on link.TagId equals tag.Id
                          where link.ArchiveFileId == fileId orderby tag.Type, tag.Name select tag.Name).ToListAsync(cancellationToken);
        var id = Guid.NewGuid();
        var stage = Path.Combine(Path.GetDirectoryName(destination)!, $".photoarchive-metadata-{id:N}" + Path.GetExtension(destination));
        var backup = Path.Combine(BackupRoot, fileId.ToString("N"), id.ToString("N") + Path.GetExtension(destination));
        var rollback = stage + ".previous";
        ValidatePath(backup);
        await using var source = new FileStream(managed, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, FileOptions.Asynchronous);
        var sourceHash = await HashAsync(source, cancellationToken);
        var previousHash = File.Exists(destination) ? await HashAsync(destination, cancellationToken) : null;
        var audit = new MetadataWriteAudit(fileId, mode, file.OriginalPath, managed, destination, stage, backup, rollback, sourceHash, previousHash, null);
        var log = new OperationLog { Id = id, OperationType = OperationType(mode), SourcePath = managed,
            DestinationPath = destination, Result = "Prepared", ErrorMessage = JsonSerializer.Serialize(audit) };
        context.OperationLogs.Add(log);
        // A durable audit must exist before creating a backup or staging file.
        await context.SaveChangesAsync(cancellationToken);
        try
        {
            var required = new Dictionary<string, long>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            void Reserve(string path, long bytes)
            {
                var root = Path.GetPathRoot(path)!;
                required[root] = checked(required.GetValueOrDefault(root) + bytes);
            }
            Reserve(stage, mode == MetadataWriteMode.EmbeddedJpeg ? checked(source.Length * 2 + 1024 * 1024) : 8 * 1024 * 1024);
            if (previousHash is not null) Reserve(backup, new FileInfo(destination).Length);
            foreach (var (root, bytes) in required)
                if ((availableSpace?.Invoke(root) ?? new DriveInfo(root).AvailableFreeSpace) < bytes)
                    throw new IOException("There is not enough free space for metadata staging and verified backups.");
            if (previousHash is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                await CopyDurablyAsync(destination, backup, cancellationToken);
                if (await HashAsync(backup, cancellationToken) != previousHash)
                    throw new IOException("Metadata backup verification failed.");
            }
            if (mode == MetadataWriteMode.EmbeddedJpeg)
            {
                source.Position = 0;
                await using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                {
                    await source.CopyToAsync(output, cancellationToken);
                    output.Flush(flushToDisk: true);
                }
                await embeddedWriter.WriteAsync(new(stage, metadata?.InferredTakenDate, false, metadata?.Title, tags), cancellationToken);
            }
            else
            {
                // The writer uses ChangeExtension; a fictitious .jpg path produces exactly the owned .xmp staging path.
                await new XmpSidecarMetadataWriter(requireTakenDate: false, overwrite: false, existingSidecarPath: previousHash is null ? null : destination).WriteAsync(
                    new(Path.ChangeExtension(stage, ".jpg"), metadata?.InferredTakenDate, true, metadata?.Title, tags), cancellationToken);
            }
            await using (var staged = new FileStream(stage, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) staged.Flush(flushToDisk: true);
            audit = audit with { WrittenHash = await HashAsync(stage, cancellationToken) };
            context.Entry(log).Property(row => row.ErrorMessage).CurrentValue = JsonSerializer.Serialize(audit);
            await context.SaveChangesAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            ValidatePath(destination);
            ValidatePath(backup);
            if (await HashAsync(managed, cancellationToken) != sourceHash
                || (File.Exists(destination) ? await HashAsync(destination, cancellationToken) : null) != previousHash)
                throw new IOException("The metadata target changed while the write was being prepared.");
            if (previousHash is null) File.Move(stage, destination, overwrite: false);
            else File.Replace(stage, destination, rollback);
            if (previousHash is not null && await HashAsync(rollback, CancellationToken.None) != previousHash)
                throw new IOException("The metadata target changed during publication. The previous file has been retained.");
            if (await HashAsync(destination, CancellationToken.None) != audit.WrittenHash)
                throw new IOException("Published metadata could not be verified.");

            context.Entry(log).Property(row => row.Result).CurrentValue = "Written";
            if (metadata?.InferredTakenDate is { } date)
                context.ManualCorrections.Add(new ManualCorrection { ArchiveFileId = fileId,
                    FieldName = mode == MetadataWriteMode.EmbeddedJpeg ? "EmbeddedDateTimeOriginal" : "SidecarDateTimeOriginal",
                    OldValue = metadata.ExifDateTimeOriginal?.ToString("O"), NewValue = date.ToString("O"),
                    Reason = "Explicit metadata write-back; previous file retained in the operation backup" });
            // Once publication starts, complete or recover it even if the caller cancels.
            await context.SaveChangesAsync(CancellationToken.None);
            TryDeleteOwned(rollback);
        }
        catch (Exception exception)
        {
            context.ChangeTracker.Clear();
            var result = exception is OperationCanceledException ? "Cancelled" : "Failed";
            try { await RestoreAsync(audit); }
            catch (Exception recovery) when (recovery is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            { result = "RecoveryRequired"; exception = new AggregateException(exception, recovery); }
            var pending = await context.OperationLogs.FindAsync([id], CancellationToken.None);
            if (pending is not null)
            {
                context.Entry(pending).Property(row => row.Result).CurrentValue = result;
                // Keep machine-readable recovery data and record the failure separately.
                context.OperationLogs.Add(new OperationLog { OperationType = OperationType(mode) + "Failure", SourcePath = managed,
                    DestinationPath = destination, Result = result, ErrorMessage = exception.Message });
                await context.SaveChangesAsync(CancellationToken.None);
            }
            throw;
        }
        finally { TryDeleteOwned(stage); TryDeleteOwned(stage + ".metadata.json"); }
    }

    private async Task RecoverPendingCoreAsync(CancellationToken cancellationToken)
    {
        await using var context = PhotoArchiveDbContextFactory.Create(databasePath);
        var pending = await context.OperationLogs.Where(row => (row.OperationType == "EmbeddedMetadataWrite" || row.OperationType == "XmpSidecarMetadataWrite")
            && row.Result == "Prepared").ToListAsync(cancellationToken);
        foreach (var log in pending)
        {
            try
            {
                var audit = JsonSerializer.Deserialize<MetadataWriteAudit>(log.ErrorMessage ?? string.Empty)
                    ?? throw new InvalidDataException("Metadata recovery audit is missing.");
                if (!Enum.IsDefined(audit.Mode) || log.OperationType != OperationType(audit.Mode))
                    throw new InvalidDataException("Metadata recovery mode is invalid.");
                var file = await context.ArchiveFiles.SingleAsync(file => file.Id == audit.FileId, cancellationToken);
                var managed = ValidateManaged(file, audit.Mode);
                var destination = audit.Mode == MetadataWriteMode.EmbeddedJpeg ? managed : XmpSidecarMetadataWriter.GetSidecarPath(managed);
                var expectedStage = Path.Combine(Path.GetDirectoryName(destination)!, $".photoarchive-metadata-{log.Id:N}" + Path.GetExtension(destination));
                var expectedBackup = Path.Combine(BackupRoot, file.Id.ToString("N"), log.Id.ToString("N") + Path.GetExtension(destination));
                if (SamePath(destination, file.OriginalPath) || !SamePath(audit.OriginalPath, file.OriginalPath) || !SamePath(audit.ManagedPath, managed) || !SamePath(audit.Destination, destination)
                    || !SamePath(audit.Stage, expectedStage) || !SamePath(audit.Backup, expectedBackup) || !SamePath(audit.Rollback, expectedStage + ".previous"))
                    throw new InvalidDataException("Metadata recovery paths no longer match the managed copy.");
                await RestoreAsync(audit);
                DeleteOwned(audit.Stage);
                DeleteOwned(audit.Stage + ".metadata.json");
                context.Entry(log).Property(row => row.Result).CurrentValue = "Recovered";
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or JsonException or ArgumentException)
            {
                context.Entry(log).Property(row => row.Result).CurrentValue = "RecoveryRequired";
                context.OperationLogs.Add(new OperationLog { OperationType = "MetadataRecoveryFailure", SourcePath = log.SourcePath,
                    DestinationPath = log.DestinationPath, Result = "RecoveryRequired", ErrorMessage = exception.Message });
            }
        }
        await context.SaveChangesAsync(cancellationToken);
    }

    private static async Task RestoreAsync(MetadataWriteAudit audit)
    {
        ValidatePath(audit.Destination);
        var currentHash = File.Exists(audit.Destination) ? await HashAsync(audit.Destination, CancellationToken.None) : null;
        if (currentHash == audit.PreviousHash) { DeleteOwned(audit.Rollback); return; }
        if (audit.WrittenHash is null || currentHash != audit.WrittenHash)
            throw new IOException("Metadata recovery found a changed target. Backups have been retained for manual recovery.");
        if (audit.PreviousHash is null) { File.Delete(audit.Destination); return; }
        var recoverySource = File.Exists(audit.Rollback) ? audit.Rollback : audit.Backup;
        ValidatePath(recoverySource);
        if (!File.Exists(recoverySource) || await HashAsync(recoverySource, CancellationToken.None) != audit.PreviousHash)
            throw new IOException("Metadata recovery backup verification failed. Files have been retained for manual recovery.");
        // Copy the verified backup; never consume the permanent backup during recovery.
        var recoveryStage = audit.Stage + ".recovery";
        ValidatePath(recoveryStage);
        if (!File.Exists(recoveryStage)) await CopyDurablyAsync(recoverySource, recoveryStage, CancellationToken.None);
        if (await HashAsync(recoveryStage, CancellationToken.None) != audit.PreviousHash)
            throw new IOException("Metadata recovery staging verification failed. Backups have been retained.");
        try
        {
            if (await HashAsync(audit.Destination, CancellationToken.None) != audit.WrittenHash)
                throw new IOException("Metadata recovery target changed. Backups have been retained.");
            File.Replace(recoveryStage, audit.Destination, null);
        }
        finally { DeleteOwned(recoveryStage); }
        DeleteOwned(audit.Rollback);
    }

    private static string ValidateManaged(ArchiveFile file, MetadataWriteMode mode)
    {
        if (string.IsNullOrWhiteSpace(file.CurrentPath) || !Path.IsPathFullyQualified(file.CurrentPath)
            || SamePath(file.CurrentPath, file.OriginalPath) || file.MediaKind != MediaKind.SupportedImage || file.Status == ArchiveFileStatus.Deleted)
            throw new InvalidOperationException("Metadata write-back requires a managed archive copy.");
        var path = Path.GetFullPath(file.CurrentPath);
        ValidatePath(path);
        ValidatePath(file.OriginalPath);
        if (!File.Exists(path)) throw new FileNotFoundException("Managed archive copy was not found.");
        if (mode == MetadataWriteMode.EmbeddedJpeg && !new[] { ".jpg", ".jpeg" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            throw new NotSupportedException("Embedded EXIF/XMP write-back supports JPEG copies only.");
        return path;
    }

    private static void ValidatePath(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("Metadata paths must be absolute.");
        if (OperatingSystem.IsWindows() && path[Path.GetPathRoot(path)!.Length..].Split(Path.DirectorySeparatorChar).Any(segment =>
            segment.EndsWith('.') || segment.EndsWith(' ') || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException("Metadata paths must not contain ambiguous Windows path segments.");
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Metadata paths must not traverse symbolic links or junctions.");
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { }
        }
    }

    private static bool SamePath(string left, string right) => string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static string OperationType(MetadataWriteMode mode) => mode == MetadataWriteMode.EmbeddedJpeg ? "EmbeddedMetadataWrite" : "XmpSidecarMetadataWrite";
    private static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return await HashAsync(stream, cancellationToken);
    }
    private static async Task<string> HashAsync(Stream stream, CancellationToken cancellationToken) => Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
    private static async Task CopyDurablyAsync(string source, string destination, CancellationToken cancellationToken)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, FileOptions.Asynchronous);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
        await input.CopyToAsync(output, cancellationToken);
        output.Flush(flushToDisk: true);
    }
    private static void DeleteOwned(string path) { if (File.Exists(path)) File.Delete(path); }
    private static void TryDeleteOwned(string path)
    {
        try { DeleteOwned(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { /* Audit retains the owned path for later cleanup. */ }
    }
}

public sealed record MetadataWriteAudit(Guid FileId, MetadataWriteMode Mode, string OriginalPath, string ManagedPath,
    string Destination, string Stage, string Backup, string Rollback, string ManagedSourceHash, string? PreviousHash, string? WrittenHash);
