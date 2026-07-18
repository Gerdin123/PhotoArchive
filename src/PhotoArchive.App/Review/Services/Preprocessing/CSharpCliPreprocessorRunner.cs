using PhotoArchive.App.Diagnostics;
using System.Diagnostics;

namespace PhotoArchive.App.Review;

public sealed class CSharpCliPreprocessorRunner : ExternalPreprocessorRunnerBase
{
    public CSharpCliPreprocessorRunner(IApplicationLogger logger, TimeSpan timeout)
        : base(logger, timeout)
    {
    }

    public override PreprocessorEngine Engine => PreprocessorEngine.CSharpCli;

    public override string DisplayName => "C# CLI preprocessor";

    protected override ProcessStartInfo CreateStartInfo(PreprocessorRunRequest request)
    {
        var projectPath = FindRepositoryFile(Path.Combine("src", "PhotoArchive.Cli", "PhotoArchive.Cli.csproj"));
        if (projectPath is not null)
        {
            return CreateStartInfo(
                "dotnet",
                ["run", "--project", projectPath, "--", "--input", request.InputRoot, "--output", request.OutputRoot, "--db", request.DatabasePath, "--execute"]);
        }

        var publishedExecutable = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "PhotoArchive.Cli.exe" : "PhotoArchive.Cli");
        if (File.Exists(publishedExecutable))
        {
            return CreateStartInfo(
                publishedExecutable,
                ["--input", request.InputRoot, "--output", request.OutputRoot, "--db", request.DatabasePath, "--execute"]);
        }

        var builtDll = FindRepositoryFile(Path.Combine("src", "PhotoArchive.Cli", "bin", "Debug", "net10.0", "PhotoArchive.Cli.dll"));
        if (builtDll is not null)
        {
            return CreateStartInfo(
                "dotnet",
                [builtDll, "--input", request.InputRoot, "--output", request.OutputRoot, "--db", request.DatabasePath, "--execute"]);
        }

        throw new FileNotFoundException("Could not find PhotoArchive.Cli executable or project file for the C# CLI preprocessor.");
    }
}
