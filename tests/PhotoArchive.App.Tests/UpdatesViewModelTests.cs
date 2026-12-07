using PhotoArchive.App.Diagnostics;
using PhotoArchive.App.Review;
using PhotoArchive.Infrastructure;

namespace PhotoArchive.App.Tests;

public sealed class UpdatesViewModelTests
{
    private static ArchiveActivityCoordinator Activity() => new(new InstalledOperationGate(null), new QuietLogger());
    private static UpdatesViewModel Model(FakeService service, ArchiveActivityCoordinator? activity = null, string[]? args = null) => new(service, activity ?? Activity(), args ?? [], new QuietLogger());

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Opening_updates_never_contacts_the_network(bool installed)
    {
        var service = new FakeService { IsInstalled = installed };
        using var model = Model(service);
        Assert.Equal(0, service.CheckCalls);
        Assert.Equal(installed, model.CanCheck);
        Assert.False(model.CanInstall);
    }

    [Fact]
    public async Task Current_version_has_no_download_or_restart_action()
    {
        var service = new FakeService { Available = null };
        using var model = Model(service);
        await model.CheckAsync();
        Assert.Contains("up to date", model.Status);
        Assert.False(model.CanDownload);
        Assert.False(model.CanInstall);
        Assert.Equal(0, service.Applied);
    }

    [Fact]
    public async Task Download_requires_confirmation_and_preserves_restart_arguments_under_an_exclusive_lease()
    {
        var activity = Activity();
        var args = new[] { "--db", @"X:\fixture 日本語\archive.db" };
        var service = new FakeService { OnApply = () =>
        {
            Assert.True(activity.IsUpdating);
            Assert.False(activity.TryBeginWork(out _));
        } };
        using var model = Model(service, activity, args);
        args[1] = "changed by caller";
        await model.CheckAsync();
        Assert.True(model.CanDownload);
        await model.DownloadAsync();
        Assert.Equal(100, model.DownloadProgress);
        Assert.True(model.CanInstall);
        Assert.Equal(0, service.Applied);
        model.ConfirmInstall();
        Assert.Equal(0, service.Applied);
        model.RequestInstall();
        model.CancelInstallCommand.Execute(null);
        Assert.False(model.IsConfirmationVisible);
        Assert.Equal(0, service.Applied);
        model.RequestInstall();
        model.ConfirmInstall();
        Assert.Equal(1, service.Applied);
        Assert.Equal(@"X:\fixture 日本語\archive.db", service.RestartArguments![1]);
        Assert.False(activity.IsUpdating);
    }

    [Fact]
    public void Cached_update_still_requires_idle_work_and_explicit_confirmation()
    {
        var activity = Activity();
        var service = new FakeService { PendingVersion = "1.0.0-beta.2" };
        using var model = Model(service, activity);
        Assert.True(model.CanInstall);
        Assert.False(model.CanCheck);
        Assert.Equal(100, model.DownloadProgress);
        Assert.True(activity.TryBeginWork(out var work));
        using (work)
        {
            Assert.True(model.HasActiveArchiveWork);
            Assert.False(model.CanInstall);
            model.RequestInstall();
            Assert.False(model.IsConfirmationVisible);
        }
        Assert.True(model.CanInstall);
        Assert.Equal(0, service.Applied);
    }

    [Fact]
    public void Work_started_after_confirmation_defers_apply_and_can_be_retried()
    {
        var activity = Activity();
        var service = new FakeService { PendingVersion = "1.0.0-beta.2" };
        using var model = Model(service, activity);
        model.RequestInstall();
        Assert.True(activity.TryBeginWork(out var work));
        using (work)
        {
            model.ConfirmInstall();
            Assert.Equal(0, service.Applied);
            Assert.Contains("archive tasks", model.Status);
        }
        model.RequestInstall();
        model.ConfirmInstall();
        Assert.Equal(1, service.Applied);
    }

    [Fact]
    public async Task Offline_check_and_failed_download_leave_the_app_available_for_retry()
    {
        var service = new FakeService { Check = _ => throw new IOException("offline fixture") };
        using var model = Model(service);
        await model.CheckAsync();
        Assert.Contains("offline", model.Status);
        Assert.True(model.CanCheck);
        service.Check = null;
        await model.CheckAsync();
        service.Download = _ => throw new IOException("interrupted fixture");
        await model.DownloadAsync();
        Assert.False(model.CanInstall);
        Assert.True(model.CanDownload);
        Assert.Equal(0, service.Applied);
        service.Download = null;
        await model.DownloadAsync();
        Assert.True(model.CanInstall);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelled_or_closed_download_never_becomes_ready(bool close)
    {
        var downloading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeService { Download = token => { downloading.SetResult(); return Task.Delay(Timeout.Infinite, token); } };
        using var model = Model(service);
        await model.CheckAsync();
        var request = model.DownloadAsync();
        await downloading.Task;
        if (close) model.Dispose(); else model.CancelDownloadCommand.Execute(null);
        await request;
        Assert.False(model.CanInstall);
        Assert.Equal(0, service.Applied);
        Assert.False(model.IsBusy);
    }

    [Fact]
    public async Task Cancellation_wins_even_if_a_downloader_returns_success_after_cancellation()
    {
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeService { Download = _ => finish.Task };
        using var model = Model(service);
        await model.CheckAsync();
        var request = model.DownloadAsync();
        model.CancelDownloadCommand.Execute(null);
        finish.SetResult();
        await request;
        Assert.False(model.CanInstall);
        Assert.Contains("cancelled", model.Status);
    }

    [Fact]
    public async Task Duplicate_check_is_ignored_while_a_request_is_pending()
    {
        var finish = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeService { Check = _ => finish.Task };
        using var model = Model(service);
        var first = model.CheckAsync();
        await model.CheckAsync();
        Assert.Equal(1, service.CheckCalls);
        finish.SetResult("1.0.0-beta.2");
        await first;
        Assert.True(model.CanDownload);
    }

    [Fact]
    public void Failed_apply_releases_exclusion_and_keeps_the_download_available()
    {
        var activity = Activity();
        var service = new FakeService { PendingVersion = "1.0.0-beta.2", OnApply = () => throw new IOException("fixture apply failure") };
        using var model = Model(service, activity);
        model.RequestInstall();
        model.ConfirmInstall();
        Assert.False(activity.IsUpdating);
        Assert.False(model.IsBusy);
        Assert.True(model.CanInstall);
        Assert.True(activity.TryBeginWork(out var work));
        work!.Dispose(); work.Dispose();
        Assert.False(activity.IsBusy);
    }

    [Fact]
    public async Task Async_application_commands_hold_activity_until_their_work_has_finished()
    {
        var activity = Activity();
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        activity.Changed += (_, _) => { if (!activity.IsBusy) ended.TrySetResult(); };
        var command = new AsyncRelayCommand(_ => finish.Task, activity: activity);
        command.Execute(null);
        Assert.True(activity.IsBusy);
        Assert.False(activity.TryBeginUpdate(out _));
        finish.SetResult();
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(activity.TryBeginUpdate(out var update));
        using (update)
        {
            Assert.False(command.CanExecute(null));
            Assert.False(activity.TryBeginWork(out _));
        }
    }

    private sealed class FakeService : IApplicationUpdateService
    {
        public bool IsInstalled { get; init; } = true;
        public string? PendingVersion { get; set; }
        public string? Available { get; init; } = "1.0.0-beta.2";
        public int CheckCalls { get; private set; }
        public int Applied { get; private set; }
        public string[]? RestartArguments { get; private set; }
        public Func<CancellationToken, Task<string?>>? Check { get; set; }
        public Func<CancellationToken, Task>? Download { get; set; }
        public Action? OnApply { get; init; }
        public Task<string?> CheckAsync(CancellationToken token) { CheckCalls++; return Check?.Invoke(token) ?? Task.FromResult(Available); }
        public async Task DownloadAsync(string version, IProgress<int> progress, CancellationToken token)
        {
            if (Download is not null) await Download(token);
            progress.Report(100);
            PendingVersion = version;
        }
        public void ApplyAndRestart(string version, string[] args) { OnApply?.Invoke(); RestartArguments = args; Applied++; }
    }

    private sealed class QuietLogger : IApplicationLogger
    {
        public string LogDirectory => "fixture";
        public void Info(string source, string message) { }
        public void Warning(string source, string message) { }
        public void Error(string source, string message, Exception? exception = null) { }
    }
}
