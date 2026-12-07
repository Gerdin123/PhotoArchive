namespace PhotoArchive.Core.Preprocessing;

public sealed record PreprocessingSettings(
    string InputRoot,
    string OutputRoot,
    bool Execute,
    bool AllowOutputInsideInput = false,
    string AppVersion = "")
{
    public string AppVersion { get; init; } = string.IsNullOrWhiteSpace(AppVersion)
        ? ApplicationVersion.Current
        : AppVersion;
}
