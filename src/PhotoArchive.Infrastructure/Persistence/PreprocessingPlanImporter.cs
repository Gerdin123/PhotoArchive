using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;
using Microsoft.EntityFrameworkCore;

namespace PhotoArchive.Infrastructure.Persistence;

public sealed class PreprocessingPlanImporter
{
    public async Task<PreprocessingImportResult> ImportAsync(
        PhotoArchiveDbContext dbContext,
        OutputPlan plan,
        CancellationToken cancellationToken = default)
    {
        return await ImportAsync(dbContext, plan, skipImportedOperations: false, cancellationToken);
    }

    internal async Task<PreprocessingImportResult> ImportManifestAsync(
        PhotoArchiveDbContext dbContext,
        OutputPlan plan,
        CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var result = await ImportAsync(dbContext, plan, skipImportedOperations: true, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private static async Task<PreprocessingImportResult> ImportAsync(
        PhotoArchiveDbContext dbContext,
        OutputPlan plan,
        bool skipImportedOperations,
        CancellationToken cancellationToken)
    {
        var fileBySource = new Dictionary<string, ArchiveFile>(StringComparer.OrdinalIgnoreCase);
        var sourcePaths = plan.Operations.Select(operation => operation.SourcePath).ToArray();
        var existingFiles = await dbContext.ArchiveFiles
            .Where(file => sourcePaths.Contains(file.OriginalPath))
            .ToDictionaryAsync(file => file.OriginalPath, StringComparer.OrdinalIgnoreCase, cancellationToken);

        var previousCopies = skipImportedOperations
            ? await dbContext.OperationLogs
                .Where(log => log.OperationType == "Copy" && log.Result == "Copied" && log.CreatedAtUtc == plan.RunStartedAtUtc)
                .Select(log => new { log.SourcePath, log.DestinationPath })
                .ToListAsync(cancellationToken)
            : [];
        var importedPaths = previousCopies.Select(log => (log.SourcePath, log.DestinationPath)).ToHashSet();
        var operationLogCount = 0;
        foreach (var operation in plan.Operations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (importedPaths.Contains((operation.SourcePath, operation.DestinationPath))
                && existingFiles.TryGetValue(operation.SourcePath, out var importedFile))
            {
                fileBySource[operation.SourcePath] = importedFile;
                continue;
            }

            var info = operation.DateEvidence is null || operation.FileSizeBytes is null ? new FileInfo(operation.SourcePath) : null;
            var archiveFile = existingFiles.TryGetValue(operation.SourcePath, out var existingFile)
                ? existingFile
                : new ArchiveFile
                {
                    OriginalPath = operation.SourcePath,
                    OriginalFileName = Path.GetFileName(operation.SourcePath),
                    Extension = Path.GetExtension(operation.SourcePath),
                    FileSizeBytes = operation.FileSizeBytes ?? (info?.Exists == true ? info.Length : 0)
                };

            archiveFile.CurrentPath = operation.ExecutionResult == "Copied" ? operation.DestinationPath : archiveFile.CurrentPath;
            archiveFile.Sha256Hash = operation.Sha256Hash;
            archiveFile.MediaKind = operation.MediaKind;
            archiveFile.Status = ToStatus(operation);
            archiveFile.ThumbnailPath = operation.ThumbnailPath ?? archiveFile.ThumbnailPath;
            archiveFile.ThumbnailStatus = operation.ThumbnailStatus ?? (operation.MediaKind is MediaKind.SupportedImage or MediaKind.SupportedVideo
                && archiveFile.Status != ArchiveFileStatus.Duplicate
                ? ThumbnailStatus.NotCreated
                : ThumbnailStatus.Skipped);
            archiveFile.UpdatedAtUtc = plan.RunStartedAtUtc;

            if (!existingFiles.ContainsKey(operation.SourcePath))
            {
                dbContext.ArchiveFiles.Add(archiveFile);
            }

            fileBySource[operation.SourcePath] = archiveFile;

            var metadata = await dbContext.PhotoMetadata.FindAsync([archiveFile.Id], cancellationToken);
            if (metadata is null)
            {
                metadata = new PhotoMetadata { ArchiveFileId = archiveFile.Id };
                dbContext.PhotoMetadata.Add(metadata);
            }

            metadata.InferredTakenDate = operation.InferredTakenDate;
            metadata.DateConfidence = operation.DateConfidence;
            metadata.FileCreatedDate = operation.DateEvidence?.FileCreatedDate
                ?? (info?.Exists == true ? new DateTimeOffset(info.CreationTimeUtc, TimeSpan.Zero) : null);
            metadata.FileModifiedDate = operation.DateEvidence?.FileModifiedDate
                ?? (info?.Exists == true ? new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero) : null);
            metadata.ExifDateTimeOriginal = operation.DateEvidence?.ExifDateTimeOriginal ?? metadata.ExifDateTimeOriginal;
            metadata.ExifCreateDate = operation.DateEvidence?.ExifCreateDate ?? metadata.ExifCreateDate;
            metadata.XmpDateCreated = operation.DateEvidence?.XmpDateCreated ?? metadata.XmpDateCreated;
            metadata.CameraMake = operation.CameraMake;
            metadata.CameraModel = operation.CameraModel;
            metadata.Width = operation.Width;
            metadata.Height = operation.Height;
            metadata.AverageColorHex = operation.AverageColorHex ?? metadata.AverageColorHex;
            metadata.PerceptualHash = operation.PerceptualHash ?? metadata.PerceptualHash;

            dbContext.OperationLogs.Add(new OperationLog
            {
                OperationType = operation.ExecutionResult == "Planned" ? "Plan" : "Copy",
                SourcePath = operation.SourcePath,
                DestinationPath = operation.DestinationPath,
                Result = operation.ExecutionResult,
                ErrorMessage = operation.ErrorMessage,
                CreatedAtUtc = plan.RunStartedAtUtc
            });
            operationLogCount++;

            if (skipImportedOperations && operation.ThumbnailStatus is ThumbnailStatus.Generated or ThumbnailStatus.Failed)
            {
                dbContext.OperationLogs.Add(new OperationLog
                {
                    OperationType = "Thumbnail",
                    SourcePath = operation.DestinationPath,
                    DestinationPath = operation.ThumbnailPath,
                    Result = operation.ThumbnailStatus.Value.ToString(),
                    ErrorMessage = operation.ThumbnailError,
                    CreatedAtUtc = plan.RunStartedAtUtc
                });
                operationLogCount++;
            }
        }

        foreach (var duplicateGroup in plan.Operations
            .Where(operation => operation.DuplicateGroupId is not null)
            .GroupBy(operation => operation.DuplicateGroupId!, StringComparer.OrdinalIgnoreCase))
        {
            var first = duplicateGroup.First();
            Guid? canonicalFileId = null;
            if (first.CanonicalSourcePath is not null
                && fileBySource.TryGetValue(first.CanonicalSourcePath, out var canonicalFile))
            {
                canonicalFileId = canonicalFile.Id;
            }

            var existingGroup = await dbContext.DuplicateGroups
                .SingleOrDefaultAsync(group => group.Hash == duplicateGroup.Key, cancellationToken);

            if (existingGroup is null)
            {
                dbContext.DuplicateGroups.Add(new DuplicateGroup
                {
                    Hash = duplicateGroup.Key,
                    CanonicalFileId = canonicalFileId,
                    CreatedAtUtc = plan.RunStartedAtUtc
                });
            }
            else
            {
                existingGroup.CanonicalFileId = canonicalFileId;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return new PreprocessingImportResult(
            ArchiveFiles: plan.Operations.Count,
            MetadataRows: plan.Operations.Count,
            DuplicateGroups: plan.Operations.Count(operation => operation.DuplicateGroupId is not null)
                == 0
                    ? 0
                    : plan.Operations
                        .Where(operation => operation.DuplicateGroupId is not null)
                        .Select(operation => operation.DuplicateGroupId)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count(),
            OperationLogs: operationLogCount);
    }

    private static ArchiveFileStatus ToStatus(PlannedFileOperation operation)
    {
        if (operation.ExecutionResult == "Planned")
        {
            return ArchiveFileStatus.Planned;
        }

        if (operation.ExecutionResult == "Failed")
        {
            return ArchiveFileStatus.NeedsReview;
        }

        return operation.IsDuplicate ? ArchiveFileStatus.Duplicate : ArchiveFileStatus.Processed;
    }
}
