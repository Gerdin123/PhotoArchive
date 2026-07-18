using PhotoArchive.Core.Preprocessing;
using PhotoArchive.App.Diagnostics;
using PhotoArchive.App.Review;
using PhotoArchive.Infrastructure;

namespace PhotoArchive.IntegrationTests;

public sealed class ProjectReferenceTests
{
    [Fact]
    public void Infrastructure_hash_service_implements_core_contract()
    {
        Assert.IsAssignableFrom<IHashService>(new FileSystemHashService());
    }

    [Fact]
    public void Preprocessor_options_are_separate_runner_implementations()
    {
        var factory = new PreprocessorRunnerFactory(
            new NullApplicationLogger(),
            new PlaceholderVideoThumbnailService(),
            TimeSpan.FromMinutes(1));

        var runners = Enum.GetValues<PreprocessorEngine>()
            .Select(factory.Create)
            .ToArray();

        Assert.All(runners, runner => Assert.IsAssignableFrom<IPreprocessorRunner>(runner));
        Assert.Equal(
            Enum.GetValues<PreprocessorEngine>().OrderBy(engine => engine).ToArray(),
            runners.Select(runner => runner.Engine).OrderBy(engine => engine).ToArray());
        Assert.Equal(runners.Length, runners.Select(runner => runner.GetType()).Distinct().Count());
        Assert.Contains(runners, runner => runner.GetType() == typeof(CSharpInProcessPreprocessorRunner));
        Assert.Contains(runners, runner => runner.GetType() == typeof(CSharpCliPreprocessorRunner));
        Assert.Contains(runners, runner => runner.GetType() == typeof(RustCliPreprocessorRunner));
    }

    private sealed class NullApplicationLogger : IApplicationLogger
    {
        public string LogDirectory => Path.GetTempPath();

        public void Info(string source, string message)
        {
        }

        public void Warning(string source, string message)
        {
        }

        public void Error(string source, string message, Exception? exception = null)
        {
        }
    }
}
