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
