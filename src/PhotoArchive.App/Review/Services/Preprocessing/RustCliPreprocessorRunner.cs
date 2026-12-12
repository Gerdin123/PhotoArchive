using PhotoArchive.App.Diagnostics;
using System.Diagnostics;

namespace PhotoArchive.App.Review;

public sealed class RustCliPreprocessorRunner : ExternalPreprocessorRunnerBase
{
    public RustCliPreprocessorRunner(IApplicationLogger logger, TimeSpan timeout, PreprocessorEngine engine = PreprocessorEngine.RustCli)
        : base(logger, timeout)
    {
        Engine = engine;
    }

    public override PreprocessorEngine Engine { get; }

    public override string DisplayName => "Rust CLI preprocessor";

    internal static PreprocessorEngine DefaultEngine => OperatingSystem.IsWindows() && FindExecutable() is not null
        ? PreprocessorEngine.RustCli : PreprocessorEngine.CSharpInProcess;

    protected override ProcessStartInfo CreateStartInfo(PreprocessorRunRequest request)
    {
        var executable = FindExecutable()
            ?? throw new FileNotFoundException("Rust CLI preprocessor is not available. Build or place Rust-preprocessor beside the app before selecting this option.");
        var assembly = typeof(RustCliPreprocessorRunner).Assembly.Location;
        var appHost = Path.ChangeExtension(assembly, OperatingSystem.IsWindows() ? ".exe" : string.Empty);
        var arguments = BuildArguments(request).ToList();
        if (Engine != PreprocessorEngine.RustCli)
            arguments.AddRange(["--analysis-mode", Engine == PreprocessorEngine.RustGrouped ? "B" : "C"]);
        return CreateStartInfo(executable, arguments.Concat(["--image-decoder", File.Exists(appHost) ? appHost : assembly]).ToArray());
    }

    private static string? FindExecutable()
    {
        var executableName = OperatingSystem.IsWindows() ? "Rust-preprocessor.exe" : "Rust-preprocessor";
        var publishedExecutable = Path.Combine(AppContext.BaseDirectory, executableName);
        var windowsExecutable = OperatingSystem.IsWindows()
            ? FindRepositoryFile(Path.Combine("src", "PhotoArchive.Preprocessor", "target", "x86_64-pc-windows-msvc", "release", executableName)) : null;
        var repositoryExecutable = FindRepositoryFile(Path.Combine("src", "PhotoArchive.Preprocessor", "target", "release", executableName));
        return File.Exists(publishedExecutable) ? publishedExecutable : windowsExecutable ?? repositoryExecutable;
    }
}
