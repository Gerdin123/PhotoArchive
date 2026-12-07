using PhotoArchive.Core;
using PhotoArchive.Infrastructure;
using Velopack;
using Velopack.Sources;

namespace PhotoArchive.App.Review;

public sealed class VelopackUpdateService : IApplicationUpdateService
{
    private readonly UpdateManager manager;
    private UpdateInfo? available;

    public VelopackUpdateService() : this(new UpdateManager(
        new GithubSource(ProductIdentity.UpdateRepositoryUrl, accessToken: null, prerelease: ApplicationVersion.Current.Contains('-')),
        new UpdateOptions { AllowVersionDowngrade = false })) { }

    internal VelopackUpdateService(UpdateManager manager) => this.manager = manager;
    internal string? InstalledVersion => manager.CurrentVersion?.ToString();
    public static IApplicationUpdateService Create()
    {
        try { return new VelopackUpdateService(); }
        catch (Exception error)
        {
            Diagnostics.AppLog.Current.Error(nameof(VelopackUpdateService), "Could not initialize updates.", error);
            return new UnavailableService();
        }
    }
    public bool IsInstalled => manager.IsInstalled && InstalledOperationGate.Current.IsInstalledLayout;
    public string? PendingVersion
    {
        get
        {
            if (!IsInstalled) return null;
            var pending = manager.UpdatePendingRestart;
            return pending is not null && pending.Version.CompareTo(manager.CurrentVersion) > 0 ? pending.Version.ToString() : null;
        }
    }

    public async Task<string?> CheckAsync(CancellationToken cancellationToken)
    {
        if (!IsInstalled) throw new InvalidOperationException("Install PhotoArchive to enable updates.");
        cancellationToken.ThrowIfCancellationRequested();
        // This SDK check is read-only and has no cancellation parameter; bound the UI wait.
        available = await manager.CheckForUpdatesAsync().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        return available?.TargetFullRelease.Version.ToString();
    }

    public async Task DownloadAsync(string version, IProgress<int> progress, CancellationToken cancellationToken)
    {
        if (available is null || available.TargetFullRelease.Version.ToString() != version)
            throw new InvalidOperationException("Check for the requested update before downloading it.");
        await manager.DownloadUpdatesAsync(available, percent => progress.Report(percent), cancellationToken);
        if (manager.UpdatePendingRestart?.Version.ToString() != version) throw new IOException("The downloaded update is incomplete.");
    }

    public void ApplyAndRestart(string version, string[] restartArguments)
    {
        var target = manager.UpdatePendingRestart;
        if (!IsInstalled || target is null || target.Version.CompareTo(manager.CurrentVersion) <= 0 || target.Version.ToString() != version)
            throw new InvalidOperationException("Download and verify the requested update before installing it.");
        manager.ApplyUpdatesAndRestart(target, restartArguments);
    }

    private sealed class UnavailableService : IApplicationUpdateService
    {
        public bool IsInstalled => false;
        public string? PendingVersion => null;
        public Task<string?> CheckAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DownloadAsync(string version, IProgress<int> progress, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void ApplyAndRestart(string version, string[] restartArguments) => throw new NotSupportedException();
    }
}
