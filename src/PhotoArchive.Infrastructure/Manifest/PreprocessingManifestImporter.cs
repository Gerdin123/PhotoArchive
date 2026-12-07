using Microsoft.EntityFrameworkCore;
using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.Infrastructure.Manifest;

public sealed class PreprocessingManifestImporter(IMetadataReader? legacyMetadataReader = null)
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly IMetadataReader legacyMetadataReader = legacyMetadataReader
        ?? new ExifToolMetadataReader(new FileSystemMetadataReader());

    public async Task<PreprocessingImportResult> ImportAsync(
        string manifestPath,
        string inputRoot,
        string outputRoot,
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        var manifest = await new PreprocessingManifestReader().ReadAsync(manifestPath, cancellationToken);
        var settings = new PreprocessingSettings(inputRoot, outputRoot, true, manifest.Settings.AllowOutputInsideInput, manifest.AppVersion);
        if (!PathComparer.Equals(NormalizeRoot(manifest.InputRoot), NormalizeRoot(inputRoot))
            || !PathComparer.Equals(NormalizeRoot(manifest.OutputRoot), NormalizeRoot(outputRoot)))
        {
            throw new InvalidDataException("The manifest roots do not match the selected archive.");
        }

        if (!manifest.Settings.Execute
            || (manifest.SchemaVersion > 0 && !manifest.ExecutionCompleted)
            || manifest.Files.Any(file => file?.ExecutionResult != "Copied"))
        {
            throw new InvalidDataException($"The manifest is not a successful execution. See '{manifestPath}'.");
        }

        var records = ValidateFiles(manifest, settings);
        var operations = new List<PlannedFileOperation>(records.Count);
        foreach (var file in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            operations.Add(await ToOperationAsync(file, manifest.SchemaVersion == 0, cancellationToken));
        }

        await using var dbContext = PhotoArchiveDbContextFactory.Create(databasePath);
        await new DatabaseUpgradeService().EnsureReadyAsync(databasePath, cancellationToken);
        var plan = new OutputPlan(settings, manifest.RunTimestampUtc, operations, ExecutionCompleted: true);
        return await new PreprocessingPlanImporter().ImportManifestAsync(dbContext, plan, cancellationToken);
    }

    private static List<ManifestFileRecord> ValidateFiles(PreprocessingManifest manifest, PreprocessingSettings settings)
    {
        var files = new List<ManifestFileRecord>(manifest.Files.Count);
        var sources = new Dictionary<string, ManifestFileRecord>(PathComparer);
        var destinations = new HashSet<string>(PathComparer);
        var canonicalHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            var source = ValidateChildPath(file.SourcePath, settings.InputRoot);
            var destination = ValidateChildPath(file.PlannedDestination, settings.OutputRoot);
            var thumbnail = file.ThumbnailPath is null
                ? null : ValidateChildPath(file.ThumbnailPath, Path.Combine(settings.OutputRoot, "Thumbnails"));
            if (file.Sha256Hash is not { Length: 64 } || !file.Sha256Hash.All(Uri.IsHexDigit)
                || file.FileSizeBytes < 0 || string.IsNullOrWhiteSpace(file.DateSource)
                || !Enum.IsDefined(file.MediaKind) || !Enum.IsDefined(file.DateConfidence)
                || file.IsDuplicate != (file.MediaKind == MediaKind.Duplicate)
                || (file.ThumbnailStatus == ThumbnailStatus.Generated && (thumbnail is null || !File.Exists(thumbnail)))
                || !File.Exists(destination))
            {
                throw new InvalidDataException($"The manifest has invalid evidence or a missing output for '{source}'.");
            }

            var canonical = file.CanonicalSourcePath is null
                ? null : ValidateChildPath(file.CanonicalSourcePath, settings.InputRoot);
            var normalized = file with { SourcePath = source, PlannedDestination = destination, CanonicalSourcePath = canonical, ThumbnailPath = thumbnail };
            if (!sources.TryAdd(source, normalized) || !destinations.Add(destination))
            {
                throw new InvalidDataException("The manifest repeats a source or destination path.");
            }

            if (!file.IsDuplicate && (!canonicalHashes.Add(file.Sha256Hash) || canonical is not null || file.DuplicateGroupId is not null))
            {
                throw new InvalidDataException($"The manifest has conflicting canonical records for '{source}'.");
            }

            files.Add(normalized);
        }

        if (destinations.Overlaps(sources.Keys))
        {
            throw new InvalidDataException("A manifest destination is also a source path.");
        }

        foreach (var file in files.Where(file => file.IsDuplicate))
        {
            if (file.CanonicalSourcePath is null
                || !sources.TryGetValue(file.CanonicalSourcePath, out var canonical)
                || canonical.IsDuplicate
                || !StringComparer.OrdinalIgnoreCase.Equals(file.Sha256Hash, canonical.Sha256Hash)
                || !StringComparer.OrdinalIgnoreCase.Equals(file.Sha256Hash, file.DuplicateGroupId))
            {
                throw new InvalidDataException($"The manifest has an invalid duplicate reference for '{file.SourcePath}'.");
            }
        }

        return files;
    }

    private async Task<PlannedFileOperation> ToOperationAsync(
        ManifestFileRecord file,
        bool isLegacy,
        CancellationToken cancellationToken)
    {
        var evidence = file.DateEvidence;
        var size = file.FileSizeBytes;
        if (isLegacy && (evidence is null || size is null))
        {
            var info = new FileInfo(file.SourcePath);
            try
            {
                if (info.Exists)
                {
                    size ??= info.Length;
                    evidence ??= await legacyMetadataReader.ReadDateEvidenceAsync(
                        new ScannedFile(info.FullName, info.Name, info.Extension, size.Value), cancellationToken);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A durable manifest remains usable if the source is offline.
            }
        }

        return new PlannedFileOperation(
            file.SourcePath, file.PlannedDestination, file.MediaKind, file.Sha256Hash.ToLowerInvariant(),
            file.InferredDate, file.DateConfidence, file.DateSource, file.IsDuplicate, file.CanonicalSourcePath,
            file.DuplicateGroupId?.ToLowerInvariant(), file.ExecutionResult, file.Error,
            evidence?.CameraMake, evidence?.CameraModel, evidence?.Width, evidence?.Height,
            size ?? 0, evidence ?? new DateInferenceEvidence(Path.GetFileName(file.SourcePath)),
            file.ThumbnailPath, file.ThumbnailStatus, file.AverageColorHex, file.PerceptualHash, file.ThumbnailError);
    }

    private static string NormalizeRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new InvalidDataException("Manifest paths must be absolute.");
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static string ValidateChildPath(string path, string root)
    {
        var fullPath = NormalizeRoot(path);
        var relative = Path.GetRelativePath(root, fullPath);
        if (Path.IsPathRooted(relative) || relative is "." or ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Manifest path '{path}' is outside '{root}'.");
        }

        if (OperatingSystem.IsWindows() && relative.Split(Path.DirectorySeparatorChar).Any(segment =>
            segment.EndsWith('.') || segment.EndsWith(' ') || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
        {
            throw new InvalidDataException($"Manifest path '{path}' contains an ambiguous Windows path segment.");
        }

        for (string? current = fullPath; current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException($"Manifest path '{path}' traverses a symbolic link or junction.");
                }
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                // Missing legacy sources are allowed. Copied destinations are checked separately.
            }
        }

        return fullPath;
    }
}
