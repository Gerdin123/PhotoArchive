using System.Diagnostics;
using PhotoArchive.App.Diagnostics;
using PhotoArchive.App.Review;

namespace PhotoArchive.IntegrationTests;

public sealed class ExternalPreprocessorRunnerTests : IDisposable
{
    private const string ProcessTreeFixture = """
        param([string] $PidFile)
        $ErrorActionPreference = 'Stop'
        $childStart = [Diagnostics.ProcessStartInfo]::new()
        $childStart.FileName = Join-Path $PSHOME 'powershell.exe'
        $childStart.Arguments = '-NoProfile -NonInteractive -Command "Start-Sleep -Seconds 60"'
        $childStart.UseShellExecute = $false
        $childStart.CreateNoWindow = $true
        $child = [Diagnostics.Process]::Start($childStart)
        [IO.File]::WriteAllText($PidFile, "$PID $($child.Id)")
        [Console]::Out.WriteLine('PROGRESS|Copying|1|2|Child started')
        Start-Sleep -Seconds 60
        """;
    private readonly string root = Path.Combine(Path.GetTempPath(), $"photoarchive-runner-tests-{Guid.NewGuid():N}");

    [WindowsFact]
    public Task Cancellation_stops_the_parent_and_child_before_returning() => AssertTreeStoppedAsync(cancel: true);

    [WindowsFact]
    public Task Timeout_stops_the_parent_and_child_before_returning() => AssertTreeStoppedAsync(cancel: false);

    [WindowsFact]
    public async Task A_helper_is_stopped_even_if_its_launcher_exits_first()
    {
        var pidFile = Path.Combine(root, "pids.txt");
        var script = ProcessTreeFixture[..ProcessTreeFixture.LastIndexOf("Start-Sleep", StringComparison.Ordinal)] + "exit 0";
        var runner = MakeRunner(TimeSpan.FromSeconds(4), script, pidFile);
        var request = Request() with { Execute = false };

        try
        {
            await runner.RunAsync(request);
        }
        catch (TimeoutException error)
        {
            Assert.Contains("Child started", error.Message);
        }

        var pids = (await File.ReadAllTextAsync(pidFile)).Split(' ').Select(int.Parse).ToArray();
        Assert.Equal(2, pids.Length);
        Assert.All(pids, pid => Assert.False(IsRunning(pid)));
    }

    [WindowsFact]
    public async Task Large_output_from_both_streams_keeps_bounded_diagnostics_and_last_progress()
    {
        var runner = MakeRunner(TimeSpan.FromSeconds(20), """
            [Console]::Out.WriteLine('early-stdout-marker')
            [Console]::Error.WriteLine('early-stderr-marker')
            for ($index = 0; $index -lt 3000; $index++) {
                [Console]::Out.WriteLine('stdout-' + $index + ('s' * 80))
                [Console]::Error.WriteLine('stderr-' + $index + ('e' * 80))
            }
            [Console]::Out.WriteLine('PROGRESS|Analyzing|6|7|Final progress')
            [Console]::Out.WriteLine('oversize-stdout-' + ('z' * 100000))
            [Console]::Error.WriteLine('last-stderr-marker')
            [Console]::Out.Write('last-stdout-marker')
            exit 19
            """);
        var reports = new List<DirectorySetupProgress>();
        var request = Request(new InlineProgress(reports.Add));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(request));
        Assert.Contains("exit code 19", error.Message);
        Assert.Contains("last-stdout-marker", error.Message);
        Assert.Contains("last-stderr-marker", error.Message);
        Assert.Contains("oversize-stdout-", error.Message);
        Assert.Contains("[truncated]", error.Message);
        Assert.Contains("Last progress:", error.Message);
        Assert.Contains("Final progress", error.Message);
        Assert.DoesNotContain("early-stdout-marker", error.Message);
        Assert.DoesNotContain("early-stderr-marker", error.Message);
        Assert.InRange(error.Message.Length, 1, 7000);
        Assert.Contains(reports, report => report.Phase == "Analyzing" && report.FilesProcessed == 6);
        Assert.False(File.Exists(request.DatabasePath));
    }

    [WindowsFact]
    public async Task Cancellation_when_process_finishes_stops_before_manifest_import()
    {
        using var cancellation = new CancellationTokenSource();
        var runner = MakeRunner(TimeSpan.FromSeconds(15), "exit 0");
        var request = Request(new InlineProgress(report =>
        {
            if (report.Phase == "Importing")
            {
                cancellation.Cancel();
            }
        }), cancellation.Token);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(request));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.False(File.Exists(request.DatabasePath));
    }

    [WindowsFact]
    public async Task Already_cancelled_requests_do_not_launch_the_preprocessor()
    {
        var runner = MakeRunner(TimeSpan.FromSeconds(15), "exit 0");
        var request = Request(cancellationToken: new CancellationToken(true));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(request));
        Assert.Equal(0, runner.LaunchAttempts);
    }

    private async Task AssertTreeStoppedAsync(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        var progress = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pidFile = Path.Combine(root, "pids.txt");
        var runner = MakeRunner(TimeSpan.FromSeconds(cancel ? 25 : 4), ProcessTreeFixture, pidFile);
        var request = Request(new InlineProgress(report =>
        {
            if (report.Phase == "Copying")
            {
                progress.TrySetResult();
            }
        }), cancellation.Token);
        var run = runner.RunAsync(request);
        try
        {
            await progress.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var pids = (await File.ReadAllTextAsync(pidFile)).Split(' ').Select(int.Parse).ToArray();
            Assert.Equal(2, pids.Length);
            if (cancel)
            {
                cancellation.Cancel();
                var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
                Assert.Equal(cancellation.Token, error.CancellationToken);
            }
            else
            {
                var error = await Assert.ThrowsAsync<TimeoutException>(() => run);
                Assert.Contains("Child started", error.Message);
            }

            Assert.All(pids, pid => Assert.False(IsRunning(pid)));
            Assert.False(File.Exists(request.DatabasePath));
        }
        finally
        {
            if (!run.IsCompleted)
            {
                cancellation.Cancel();
                try
                {
                    await run.WaitAsync(TimeSpan.FromSeconds(8));
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
    }

    private ScriptRunner MakeRunner(TimeSpan timeout, string contents, params string[] arguments)
    {
        Directory.CreateDirectory(root);
        var script = Path.Combine(root, "fixture.ps1");
        File.WriteAllText(script, contents);
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        return new ScriptRunner(new FileApplicationLogger(Path.Combine(root, "logs")), timeout,
            executable, ["-NoProfile", "-NonInteractive", "-File", script, .. arguments]);
    }

    private PreprocessorRunRequest Request(IProgress<DirectorySetupProgress>? progress = null, CancellationToken cancellationToken = default) =>
        new(Path.Combine(root, "input"), Path.Combine(root, "output"), Path.Combine(root, "archive.db"),
            progress, DateTimeOffset.UtcNow, cancellationToken);

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class ScriptRunner(IApplicationLogger logger, TimeSpan timeout, string executable, string[] arguments)
        : ExternalPreprocessorRunnerBase(logger, timeout)
    {
        public override PreprocessorEngine Engine => PreprocessorEngine.CSharpCli;
        public override string DisplayName => "Fixture preprocessor";
        public int LaunchAttempts { get; private set; }

        protected override ProcessStartInfo CreateStartInfo(PreprocessorRunRequest request)
        {
            LaunchAttempts++;
            return CreateStartInfo(executable, arguments);
        }
    }

    private sealed class InlineProgress(Action<DirectorySetupProgress> report) : IProgress<DirectorySetupProgress>
    {
        public void Report(DirectorySetupProgress value) => report(value);
    }

    private sealed class WindowsFactAttribute : FactAttribute
    {
        public WindowsFactAttribute()
        {
            if (!OperatingSystem.IsWindows())
            {
                Skip = "The process fixture uses Windows PowerShell.";
            }
        }
    }
}
