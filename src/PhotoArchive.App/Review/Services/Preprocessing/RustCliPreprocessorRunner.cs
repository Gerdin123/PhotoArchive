using PhotoArchive.App.Diagnostics;
using System.Diagnostics;

namespace PhotoArchive.App.Review;

public sealed class RustCliPreprocessorRunner : ExternalPreprocessorRunnerBase
{
    public RustCliPreprocessorRunner(IApplicationLogger logger, TimeSpan timeout)
        : base(logger, timeout)
    {
    }

    public override PreprocessorEngine Engine => PreprocessorEngine.RustCli;

    public override string DisplayName => "Rust CLI preprocessor";

    protected override ProcessStartInfo CreateStartInfo(PreprocessorRunRequest request)
    {
        var executableName = OperatingSystem.IsWindows() ? "Rust-preprocessor.exe" : "Rust-preprocessor";
        var publishedExecutable = Path.Combine(AppContext.BaseDirectory, executableName);
        var repositoryExecutable = FindRepositoryFile(Path.Combine("src", "PhotoArchive.Preprocessor", "target", "release", executableName));
        var executable = File.Exists(publishedExecutable) ? publishedExecutable : repositoryExecutable;
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            throw new FileNotFoundException("Rust CLI preprocessor is not available yet. Build or place Rust-preprocessor beside the app before selecting this option.");
        }

        return CreateStartInfo(
            executable,
            ["--input", request.InputRoot, "--output", request.OutputRoot, "--db", request.DatabasePath, "--execute"]);
    }
}
