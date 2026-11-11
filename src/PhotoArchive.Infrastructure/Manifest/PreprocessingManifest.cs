namespace PhotoArchive.Infrastructure.Manifest;

public sealed record PreprocessingManifest(
    string AppVersion,
    DateTimeOffset RunTimestampUtc,
    string InputRoot,
    string OutputRoot,
    ManifestSettings Settings,
    IReadOnlyList<ManifestFileRecord> Files,
    int SchemaVersion = 0,
    bool ExecutionCompleted = false)
{
    public const int CurrentSchemaVersion = 1;
}

public sealed record ManifestSettings(bool Execute, bool AllowOutputInsideInput);
