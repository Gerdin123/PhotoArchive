using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.Infrastructure.Manifest;

public sealed class PreprocessingManifestWriter
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public Task<string> WriteAsync(
        OutputPlan plan,
        CancellationToken cancellationToken = default,
        string? manifestPath = null)
    {
        return WriteAsync(plan, thumbnailStates: null, cancellationToken, manifestPath);
    }

    public async Task<string> WriteAsync(
        OutputPlan plan,
        PhotoArchiveDbContext dbContext,
        CancellationToken cancellationToken = default,
        string? manifestPath = null)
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

        return await WriteAsync(plan, thumbnailStates, cancellationToken, manifestPath);
    }

    private async Task<string> WriteAsync(
        OutputPlan plan,
        IReadOnlyDictionary<string, ManifestThumbnailState>? thumbnailStates,
        CancellationToken cancellationToken,
        string? manifestPath)
    {
        var manifest = new PreprocessingManifest(
            AppVersion: plan.Settings.AppVersion,
            RunTimestampUtc: plan.RunStartedAtUtc,
            InputRoot: plan.Settings.InputRoot,
            OutputRoot: plan.Settings.OutputRoot,
            Settings: new ManifestSettings(
                plan.Settings.Execute,
                plan.Settings.AllowOutputInsideInput),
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
                    ThumbnailPath: thumbnailState?.ThumbnailPath ?? operation.ThumbnailPath,
                    ThumbnailStatus: thumbnailState?.ThumbnailStatus ?? operation.ThumbnailStatus,
                    FileSizeBytes: operation.FileSizeBytes,
                    DateEvidence: operation.DateEvidence,
                    AverageColorHex: operation.AverageColorHex,
                    PerceptualHash: operation.PerceptualHash,
                    ThumbnailError: operation.ThumbnailError);
            }).ToList(),
            SchemaVersion: PreprocessingManifest.CurrentSchemaVersion,
            ExecutionCompleted: plan.ExecutionCompleted);

        var manifestDirectory = Path.Combine(plan.Settings.OutputRoot, "Manifests");
        var fileName = $"preprocessing-{plan.RunStartedAtUtc:yyyyMMdd-HHmmss-fffffff}.json";
        var path = GetManifestPath(plan.Settings.OutputRoot, manifestPath ?? Path.Combine(manifestDirectory, fileName));

        Directory.CreateDirectory(manifestDirectory);
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, manifest, JsonOptions, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }

        return path;
    }

    public static string GetManifestPath(string outputRoot, string manifestPath)
    {
        var path = Path.GetFullPath(manifestPath);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.GetDirectoryName(path), Path.GetFullPath(Path.Combine(outputRoot, "Manifests")), comparison)
            || !Path.GetFileName(path).StartsWith("preprocessing-", StringComparison.Ordinal)
            || !Path.GetExtension(path).Equals(".json", comparison))
        {
            throw new ArgumentException("The manifest path must be a preprocessing JSON file in the output Manifests folder.", nameof(manifestPath));
        }

        return path;
    }
}

internal sealed record ManifestThumbnailState(string? ThumbnailPath, ThumbnailStatus ThumbnailStatus);
