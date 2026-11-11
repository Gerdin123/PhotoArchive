using System.Text.Json;

namespace PhotoArchive.Infrastructure.Manifest;

public sealed class PreprocessingManifestReader
{
    public async Task<PreprocessingManifest> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        try
        {
            var manifest = await JsonSerializer.DeserializeAsync<PreprocessingManifest>(
                stream, PreprocessingManifestWriter.JsonOptions, cancellationToken);
            if (manifest is null
                || manifest.SchemaVersion is < 0 or > PreprocessingManifest.CurrentSchemaVersion
                || manifest.Settings is null
                || manifest.Files is null
                || string.IsNullOrWhiteSpace(manifest.AppVersion)
                || manifest.RunTimestampUtc == default)
            {
                throw new InvalidDataException("The preprocessing manifest is incomplete or uses an unsupported schema version.");
            }

            return manifest;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The preprocessing manifest contains invalid JSON or field values.", exception);
        }
    }
}
