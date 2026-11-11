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
        var arguments = BuildArguments(request);
        var executableName = OperatingSystem.IsWindows() ? "PhotoArchive.Cli.exe" : "PhotoArchive.Cli";
        var publishedExecutable = Path.Combine(AppContext.BaseDirectory, executableName);
        if (File.Exists(publishedExecutable))
        {
            return CreateStartInfo(publishedExecutable, arguments);
        }

        var projectPath = FindRepositoryFile(Path.Combine("src", "PhotoArchive.Cli", "PhotoArchive.Cli.csproj"));
        if (projectPath is not null)
        {
            return CreateStartInfo(
                "dotnet",
                ["run", "--project", projectPath, "--", .. arguments]);
        }

        var builtDll = FindRepositoryFile(Path.Combine("src", "PhotoArchive.Cli", "bin", "Debug", "net10.0", "PhotoArchive.Cli.dll"));
        if (builtDll is not null)
        {
            return CreateStartInfo(
                "dotnet",
                [builtDll, .. arguments]);
        }

        throw new FileNotFoundException("Could not find PhotoArchive.Cli executable or project file for the C# CLI preprocessor.");
    }
}
