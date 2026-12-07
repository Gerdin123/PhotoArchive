using System.Diagnostics;
using System.Security.Cryptography;
using PhotoArchive.App.Diagnostics;
using PhotoArchive.App.Review;
using PhotoArchive.Infrastructure;

namespace PhotoArchive.IntegrationTests;

public sealed class InstalledOperationGateTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("photoarchive-installed-guard-").FullName;
    private string Package => Path.Combine(root, "installed");

    [Fact]
    public void Shared_work_blocks_replacement_until_every_lease_finishes_and_exclusive_update_blocks_new_work()
    {
        Directory.CreateDirectory(Package);
        var gate = new InstalledOperationGate(Package);
        var first = gate.AcquireWork();
        var second = gate.AcquireWork();
        try
        {
            Assert.False(gate.TryAcquireUpdate(out _));
            first.Dispose();
            Assert.False(gate.TryAcquireUpdate(out _));
            second.Dispose();
            Assert.True(gate.TryAcquireUpdate(out var update));
            using (update) Assert.Throws<IOException>(() => gate.AcquireWork());
            using var next = gate.AcquireWork();
        }
        finally { first.Dispose(); second.Dispose(); }
        Assert.True(File.Exists(Path.Combine(Package, InstalledOperationGate.FileName)));
        Assert.Equal(0, new FileInfo(Path.Combine(Package, InstalledOperationGate.FileName)).Length);
    }

    [Fact]
    public void Another_process_work_lease_defers_confirmed_install_without_discarding_the_download()
    {
        Directory.CreateDirectory(Package);
        var gate = new InstalledOperationGate(Package);
        var activity = new ArchiveActivityCoordinator(gate, new QuietLogger());
        var service = new ReadyService();
        using var model = new UpdatesViewModel(service, activity, [], new QuietLogger());
        using (gate.AcquireWork())
        {
            Assert.False(activity.IsBusy);
            model.RequestInstall();
            model.ConfirmInstall();
            Assert.Equal(0, service.Applied);
            Assert.Contains("archive tasks", model.Status);
        }
        model.RequestInstall();
        model.ConfirmInstall();
        Assert.Equal(1, service.Applied);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Installed_Rust_shares_CSharp_work_leases_and_refuses_an_exclusive_update(bool updateActive)
    {
        var executable = PrepareRust();
        var gate = new InstalledOperationGate(Package);
        IDisposable? held;
        if (updateActive) Assert.True(gate.TryAcquireUpdate(out held));
        else held = gate.AcquireWork();
        using (held)
        {
            var input = Path.Combine(root, "input");
            var output = Path.Combine(root, "archive");
            Directory.CreateDirectory(input);
            var original = Path.Combine(input, "fixture.txt");
            await File.WriteAllTextAsync(original, "generated lease fixture");
            var hash = SHA256.HashData(await File.ReadAllBytesAsync(original));
            var result = await RunRustAsync(executable, input, output);
            Assert.Equal(updateActive ? 2 : 0, result.Code);
            Assert.Equal(hash, SHA256.HashData(await File.ReadAllBytesAsync(original)));
            Assert.Equal(!updateActive, Directory.Exists(Path.Combine(output, "Manifests")));
        }
        Assert.True(gate.TryAcquireUpdate(out var final));
        final!.Dispose();
    }

    [Fact]
    public async Task Installed_Rust_refuses_archive_output_inside_the_program_installation()
    {
        var executable = PrepareRust();
        var input = Path.Combine(root, "input");
        var output = Path.Combine(Package, "must-not-be-created");
        Directory.CreateDirectory(input);
        await File.WriteAllTextAsync(Path.Combine(input, "fixture.txt"), "preserve fixture");
        var result = await RunRustAsync(executable, input, output);
        Assert.Equal(2, result.Code);
        Assert.Contains("outside the program installation", result.Error);
        Assert.False(Directory.Exists(output));
        Assert.Equal("preserve fixture", await File.ReadAllTextAsync(Path.Combine(input, "fixture.txt")));
    }

    private string PrepareRust()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "PhotoArchive.slnx"))) repository = repository.Parent;
        Assert.NotNull(repository);
        var source = Path.Combine(repository.FullName, "src", "PhotoArchive.Preprocessor", "target", "x86_64-pc-windows-msvc", "release", "Rust-preprocessor.exe");
        Assert.True(File.Exists(source), "Build the Windows-target Rust release before installed-process verification.");
        var current = Path.Combine(Package, "current");
        Directory.CreateDirectory(current);
        File.WriteAllBytes(Path.Combine(Package, "Update.exe"), [0]);
        var executable = Path.Combine(current, "Rust-preprocessor.exe");
        File.Copy(source, executable);
        return executable;
    }

    private static async Task<(int Code, string Error)> RunRustAsync(string executable, string input, string output)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "--input", input, "--output", output }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            await stdout;
            return (process.ExitCode, await stderr);
        }
        finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
    }

    private sealed class ReadyService : IApplicationUpdateService
    {
        public bool IsInstalled => true;
        public string? PendingVersion => "1.0.0-beta.2";
        public int Applied { get; private set; }
        public Task<string?> CheckAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public Task DownloadAsync(string version, IProgress<int> progress, CancellationToken cancellationToken) => Task.CompletedTask;
        public void ApplyAndRestart(string version, string[] restartArguments) => Applied++;
    }

    private sealed class QuietLogger : IApplicationLogger
    {
        public string LogDirectory => "fixture";
        public void Info(string source, string message) { }
        public void Warning(string source, string message) { }
        public void Error(string source, string message, Exception? exception = null) { }
    }

    public void Dispose() => Directory.Delete(root, true);
}
