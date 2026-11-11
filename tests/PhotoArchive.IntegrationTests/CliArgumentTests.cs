using System.Diagnostics;
using PhotoArchive.Infrastructure.Manifest;

namespace PhotoArchive.IntegrationTests;

public sealed class CliArgumentTests
{
    [Theory]
    [InlineData("--input, --execute", "requires a value")]
    [InlineData("--input=, --execute", "requires a value")]
    [InlineData("input, --unknown", "Unknown option")]
    [InlineData("input, --execute=yes", "takes no value")]
    [InlineData("input, --execute, --execute", "appear once")]
    [InlineData("--input=a, --INPUT=b", "only once")]
    [InlineData("input, output, --input=a", "ambiguous paths")]
    [InlineData("input, output, third", "ambiguous paths")]
    [InlineData("input, --db=archive.db", "--db requires")]
    [InlineData("input, --write-all-metadata", "requires --write-metadata")]
    [InlineData("--write-metadata, --execute, --db=archive.db", "accepts only")]
    [InlineData("--write-metadata", "requires --db")]
    [InlineData("input, --manifest=outside.json", "Manifests folder")]
    public void Invalid_options_have_actionable_errors(string arguments, string expectedError)
    {
        Assert.False(CliOptions.TryParse(arguments.Split(", "), out var options, out var error));
        Assert.Null(options);
        Assert.Contains(expectedError, error);
    }

    [Theory]
    [InlineData("input, output")]
    [InlineData("--input=input, --output=output")]
    [InlineData("input, --output, output")]
    [InlineData("--input, input, output")]
    public void Unambiguous_legacy_and_named_paths_are_retained(string arguments)
    {
        Assert.True(CliOptions.TryParse(arguments.Split(", "), out var options, out var error), error);
        Assert.Equal(Path.GetFullPath("input"), options.InputRoot);
        Assert.Equal(Path.GetFullPath("output"), options.OutputRoot);
        Assert.False(options.Execute);
    }

    [Fact]
    public void Explicit_metadata_write_can_still_use_the_database_without_execute()
    {
        Assert.True(CliOptions.TryParse(["--write-metadata", "--db", "archive.db", "--write-all-metadata"], out var options, out var error), error);
        Assert.True(options.WriteMetadata);
        Assert.True(options.WriteAllMetadata);
        Assert.False(options.Execute);
        Assert.Equal(Path.GetFullPath("archive.db"), options.DatabasePath);
    }

    [Fact]
    public async Task Executable_rejects_invalid_dry_run_before_creating_output_or_database()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-cli-options-{Guid.NewGuid():N}");
        var output = Path.Combine(root, "output");
        var database = Path.Combine(root, "archive.db");
        var result = await RunAsync(root, output, "--db", database);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--db requires --execute or --write-metadata", result.Error);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task Executable_accepts_positional_paths_and_writes_a_dry_run_manifest()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-cli-dry-run-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        Directory.CreateDirectory(input);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(input, "20070414.txt"), "fixture");
            var result = await RunAsync(input, output);
            Assert.True(result.ExitCode == 0, result.Error);
            var manifestPath = Assert.Single(Directory.GetFiles(Path.Combine(output, "Manifests"), "*.json"));
            var manifest = await new PreprocessingManifestReader().ReadAsync(manifestPath);
            Assert.False(manifest.Settings.Execute);
            var planned = Assert.Single(manifest.Files);
            Assert.Equal("Planned", planned.ExecutionResult);
            Assert.False(File.Exists(planned.PlannedDestination));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    internal static async Task<(int ExitCode, string Error)> RunAsync(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        startInfo.ArgumentList.Add(typeof(CliOptions).Assembly.Location);
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await output;
            return (process.ExitCode, await error);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
