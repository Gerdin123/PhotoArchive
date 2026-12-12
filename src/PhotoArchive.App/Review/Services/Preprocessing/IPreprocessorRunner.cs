namespace PhotoArchive.App.Review;

public interface IPreprocessorRunner
{
    PreprocessorEngine Engine { get; }

    string DisplayName { get; }

    void ValidateAvailable(PreprocessorRunRequest request);

    Task<PreprocessorRunResult> RunAsync(PreprocessorRunRequest request);
}

public sealed record PreprocessorRunRequest(
    string InputRoot,
    string OutputRoot,
    string DatabasePath,
    IProgress<DirectorySetupProgress>? Progress,
    DateTimeOffset ProgressStartedAtUtc,
    CancellationToken CancellationToken)
{
    public string ManifestPath { get; init; } = Path.Combine(
        OutputRoot, "Manifests", $"preprocessing-{ProgressStartedAtUtc:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
    public bool Execute { get; init; } = true;
    public bool AllowOutputInsideInput { get; init; }
    public bool PreviewReplacingOutput { get; init; }
    public string? ApprovedManifestPath { get; init; }
}

public sealed record PreprocessorRunResult(
    string DatabasePath,
    string OutputRoot,
    int ImportedFiles,
    string Message);

