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
    CancellationToken CancellationToken);

public sealed record PreprocessorRunResult(
    string DatabasePath,
    string OutputRoot,
    int ImportedFiles,
    string Message);

