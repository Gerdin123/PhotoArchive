using System.Windows.Input;
using PhotoArchive.App.Diagnostics;
using PhotoArchive.Core;

namespace PhotoArchive.App.Review;

public sealed class UpdatesViewModel : ObservableViewModel, IDisposable
{
    private readonly IApplicationUpdateService service;
    private readonly ArchiveActivityCoordinator activity;
    private readonly IApplicationLogger logger;
    private readonly string[] restartArguments;
    private readonly SynchronizationContext? context = SynchronizationContext.Current;
    private CancellationTokenSource? active;
    private string? available;
    private string? downloaded;
    private string status;
    private bool busy;
    private bool confirmation;
    private bool disposed;
    private int progress;

    public UpdatesViewModel(IApplicationUpdateService service, ArchiveActivityCoordinator activity, string[] restartArguments, IApplicationLogger? logger = null)
    {
        this.service = service;
        this.activity = activity;
        this.logger = logger ?? AppLog.Current;
        this.restartArguments = restartArguments.ToArray();
        try { downloaded = service.PendingVersion; }
        catch (Exception error) { this.logger.Error(nameof(UpdatesViewModel), "Could not inspect a cached update.", error); }
        progress = downloaded is null ? 0 : 100;
        status = !service.IsInstalled ? "Install PhotoArchive to enable updates." : downloaded is null
            ? "Check for a new version when you are ready." : $"Update {downloaded} is ready to install.";
        CheckCommand = new AsyncRelayCommand(_ => CheckAsync(), _ => CanCheck, trackArchiveActivity: false);
        DownloadCommand = new AsyncRelayCommand(_ => DownloadAsync(), _ => CanDownload, trackArchiveActivity: false);
        RequestInstallCommand = new RelayCommand(_ => RequestInstall(), _ => CanInstall);
        ConfirmInstallCommand = new RelayCommand(_ => ConfirmInstall(), _ => IsConfirmationVisible && !IsBusy && !HasActiveArchiveWork && !activity.IsUpdating);
        CancelInstallCommand = new RelayCommand(_ => { IsConfirmationVisible = false; Refresh(); });
        CancelDownloadCommand = new RelayCommand(_ => active?.Cancel(), _ => IsBusy);
        CloseCommand = new RelayCommand(_ => CloseRequested?.Invoke(this, EventArgs.Empty));
        activity.Changed += ActivityChanged;
    }

    public string? TargetVersion => downloaded;
    public string CurrentVersion => ApplicationVersion.Current;
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public bool IsBusy { get => busy; private set { SetProperty(ref busy, value); Refresh(); } }
    public int DownloadProgress { get => progress; private set => SetProperty(ref progress, value); }
    public bool IsConfirmationVisible
    {
        get => confirmation;
        private set
        {
            if (SetProperty(ref confirmation, value)) OnPropertyChanged(nameof(DialogHeight));
        }
    }

    public double DialogHeight => IsConfirmationVisible ? 255 : 550;
    public bool HasActiveArchiveWork => activity.IsBusy;
    public bool CanCheck => !disposed && service.IsInstalled && !IsBusy && downloaded is null && !confirmation;
    public bool CanDownload => CanCheck && available is not null;
    public bool CanInstall => !disposed && !IsBusy && downloaded is not null && !activity.IsBusy && !activity.IsUpdating && !confirmation;
    public ICommand CheckCommand { get; }
    public ICommand DownloadCommand { get; }
    public ICommand RequestInstallCommand { get; }
    public ICommand ConfirmInstallCommand { get; }
    public ICommand CancelInstallCommand { get; }
    public ICommand CancelDownloadCommand { get; }
    public ICommand CloseCommand { get; }
    public event EventHandler? CloseRequested;

    public async Task CheckAsync()
    {
        if (!CanCheck) return;
        active = new CancellationTokenSource();
        IsBusy = true;
        Status = "Checking for updates...";
        try
        {
            available = await service.CheckAsync(active.Token);
            active.Token.ThrowIfCancellationRequested();
            Status = available is null ? "PhotoArchive is up to date." : $"Update {available} is available.";
        }
        catch (OperationCanceledException) { Status = "Update check cancelled."; }
        catch (Exception error)
        {
            logger.Error(nameof(UpdatesViewModel), "Update check failed.", error);
            Status = "Updates could not be checked. You can keep using PhotoArchive offline.";
        }
        finally { FinishRequest(); }
    }

    public async Task DownloadAsync()
    {
        if (!CanDownload) return;
        active = new CancellationTokenSource();
        IsBusy = true;
        DownloadProgress = 0;
        Status = $"Downloading update {available}...";
        try
        {
            var version = available!;
            var request = active;
            await service.DownloadAsync(version, new Progress<int>(value =>
            {
                if (!disposed && ReferenceEquals(active, request)) DownloadProgress = Math.Clamp(value, 0, 100);
            }), request.Token);
            request.Token.ThrowIfCancellationRequested();
            downloaded = version;
            OnPropertyChanged(nameof(TargetVersion));
            DownloadProgress = 100;
            Status = $"Update {version} is ready to install.";
        }
        catch (OperationCanceledException) { Status = "Download cancelled. The installed version is unchanged."; }
        catch (Exception error)
        {
            logger.Error(nameof(UpdatesViewModel), "Update download failed.", error);
            Status = "The update could not be downloaded. Try again later.";
        }
        finally { FinishRequest(); }
    }

    public void RequestInstall()
    {
        if (!CanInstall) return;
        IsConfirmationVisible = true;
        Refresh();
    }

    public void ConfirmInstall()
    {
        if (disposed || !IsConfirmationVisible || IsBusy || downloaded is null) return;
        IsConfirmationVisible = false;
        if (!activity.TryBeginUpdate(out var lease))
        {
            Status = "Finish or stop archive tasks before installing this update.";
            Refresh();
            return;
        }
        using (lease)
        {
            IsBusy = true;
            Status = "Restarting PhotoArchive to install the update...";
            try { service.ApplyAndRestart(downloaded, restartArguments); }
            catch (Exception error)
            {
                logger.Error(nameof(UpdatesViewModel), "Could not start the update.", error);
                Status = "The update could not be started. You can retry when your work is saved.";
            }
            finally { IsBusy = false; }
        }
        Refresh();
    }

    private void FinishRequest()
    {
        active?.Dispose();
        active = null;
        IsBusy = false;
    }

    private void ActivityChanged(object? sender, EventArgs args)
    {
        if (context is null || ReferenceEquals(SynchronizationContext.Current, context)) Refresh();
        else context.Post(_ => { if (!disposed) Refresh(); }, null);
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(CanCheck)); OnPropertyChanged(nameof(CanDownload)); OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(HasActiveArchiveWork));
        (CheckCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (DownloadCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (RequestInstallCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (ConfirmInstallCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (CancelDownloadCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    public void Dispose()
    {
        disposed = true;
        activity.Changed -= ActivityChanged;
        active?.Cancel();
    }
}
