using PhotoArchive.Infrastructure;

namespace PhotoArchive.App.Review;

public sealed class ArchiveActivityCoordinator(InstalledOperationGate gate, Diagnostics.IApplicationLogger? logger = null) : ObservableViewModel
{
    private readonly Diagnostics.IApplicationLogger logger = logger ?? Diagnostics.AppLog.Current;
    public static ArchiveActivityCoordinator Current { get; } = new(InstalledOperationGate.Current);
    private readonly object sync = new();
    private int active;
    private bool updating;
    private bool blocked;
    public event EventHandler? Changed;
    public bool IsBusy { get { lock (sync) return active > 0; } }
    public bool IsUpdating { get { lock (sync) return updating; } }
    public bool IsBlocked { get { lock (sync) return blocked; } }

    public bool TryBeginWork(out IDisposable? lease)
    {
        bool notify;
        var started = false;
        lock (sync)
        {
            lease = null;
            IDisposable? native = null;
            try
            {
                if (!updating) native = gate.AcquireWork();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                logger.Error(nameof(ArchiveActivityCoordinator), "Could not acquire the installed-work lease.", error);
            }
            if (native is null) { blocked = true; notify = true; }
            else
            {
                started = true;
                notify = active++ == 0 || blocked;
                blocked = false;
                lease = new Lease(() =>
                {
                    native.Dispose();
                    bool idle;
                    lock (sync) idle = --active == 0;
                    if (idle) Notify();
                });
            }
        }
        if (notify) Notify();
        return started;
    }

    public bool TryBeginUpdate(out IDisposable? lease)
    {
        lock (sync)
        {
            lease = null;
            if (active > 0 || updating || !gate.TryAcquireUpdate(out var native)) return false;
            updating = true;
            lease = new Lease(() =>
            {
                native!.Dispose();
                lock (sync) updating = false;
                Notify();
            });
        }
        Notify();
        return true;
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsUpdating));
        OnPropertyChanged(nameof(IsBlocked));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private Action? release = release;
        public void Dispose() => Interlocked.Exchange(ref release, null)?.Invoke();
    }
}
