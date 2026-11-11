using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.Infrastructure.Manifest;

public sealed class PreprocessingManifestWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public Task<string> WriteAsync(OutputPlan plan, CancellationToken cancellationToken = default)
    {
        return WriteAsync(plan, thumbnailStates: null, cancellationToken);
    }

    public async Task<string> WriteAsync(
        OutputPlan plan,
        PhotoArchiveDbContext dbContext,
        CancellationToken cancellationToken = default)
    {
        var sourcePaths = plan.Operations.Select(operation => operation.SourcePath).ToArray();
        var thumbnailRows = await dbContext.ArchiveFiles
            .Where(file => sourcePaths.Contains(file.OriginalPath))
            .Select(file => new
            {
                file.OriginalPath,
                file.ThumbnailPath,
                file.ThumbnailStatus
            })
            .ToListAsync(cancellationToken);
        var thumbnailStates = thumbnailRows.ToDictionary(
                file => file.OriginalPath,
                file => new ManifestThumbnailState(file.ThumbnailPath, file.ThumbnailStatus),
                StringComparer.OrdinalIgnoreCase);

        return await WriteAsync(plan, thumbnailStates, cancellationToken);
    }

    private async Task<string> WriteAsync(
        OutputPlan plan,
        IReadOnlyDictionary<string, ManifestThumbnailState>? thumbnailStates,
        CancellationToken cancellationToken)
    {
        var manifest = new PreprocessingManifest(
            AppVersion: plan.Settings.AppVersion,
            RunTimestampUtc: plan.RunStartedAtUtc,
            InputRoot: plan.Settings.InputRoot,
            OutputRoot: plan.Settings.OutputRoot,
            Settings: new
            {
                plan.Settings.Execute,
                plan.Settings.AllowOutputInsideInput
            },
            Files: plan.Operations.Select(operation =>
            {
                ManifestThumbnailState? thumbnailState = null;
                thumbnailStates?.TryGetValue(operation.SourcePath, out thumbnailState);
                return new ManifestFileRecord(
                    SourcePath: operation.SourcePath,
                    PlannedDestination: operation.DestinationPath,
                    Sha256Hash: operation.Sha256Hash,
                    MediaKind: operation.MediaKind,
                    InferredDate: operation.InferredTakenDate,
                    DateConfidence: operation.DateConfidence,
                    DateSource: operation.DateSource,
                    IsDuplicate: operation.IsDuplicate,
                    DuplicateGroupId: operation.DuplicateGroupId,
                    CanonicalSourcePath: operation.CanonicalSourcePath,
                    ExecutionResult: operation.ExecutionResult,
                    Error: operation.ErrorMessage,
                    ThumbnailPath: thumbnailState?.ThumbnailPath,
                    ThumbnailStatus: thumbnailState?.ThumbnailStatus);
            }).ToList());

        var manifestDirectory = Path.Combine(plan.Settings.OutputRoot, "Manifests");
        Directory.CreateDirectory(manifestDirectory);

        var fileName = $"preprocessing-{plan.RunStartedAtUtc:yyyyMMdd-HHmmss}.json";
        var path = Path.Combine(manifestDirectory, fileName);
        await using var stream = File.Create(path);
        await JsonSerializer.SerializeAsync(stream, manifest, JsonOptions, cancellationToken);
        return path;
    }
}

internal sealed record ManifestThumbnailState(string? ThumbnailPath, ThumbnailStatus ThumbnailStatus);
