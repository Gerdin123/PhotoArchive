using System.Windows.Input;

namespace PhotoArchive.App.Review;

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> execute;
    private readonly Predicate<object?>? canExecute;

    public RelayCommand(Action<object?> execute, Predicate<object?>? canExecute = null)
    {
        this.execute = execute;
        this.canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter)
    {
        return canExecute?.Invoke(parameter) ?? true;
    }

    public void Execute(object? parameter)
    {
        execute(parameter);
    }

    public void RaiseCanExecuteChanged()
    {
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}

public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<object?, Task> executeAsync;
    private readonly Predicate<object?>? canExecute;
    private bool isExecuting;
    private readonly bool trackArchiveActivity;
    private readonly ArchiveActivityCoordinator activity;

    public AsyncRelayCommand(Func<object?, Task> executeAsync, Predicate<object?>? canExecute = null, bool trackArchiveActivity = true, ArchiveActivityCoordinator? activity = null)
    {
        this.executeAsync = executeAsync;
        this.canExecute = canExecute;
        this.trackArchiveActivity = trackArchiveActivity;
        this.activity = activity ?? ArchiveActivityCoordinator.Current;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter)
    {
        return !isExecuting && (!trackArchiveActivity || !activity.IsUpdating) && (canExecute?.Invoke(parameter) ?? true);
    }

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        IDisposable? activityLease = null;
        if (trackArchiveActivity && !activity.TryBeginWork(out activityLease)) return;
        using var heldActivity = activityLease;
        try
        {
            isExecuting = true;
            RaiseCanExecuteChanged();
            await executeAsync(parameter);
        }
        finally
        {
            isExecuting = false;
            RaiseCanExecuteChanged();
        }
    }

    public void RaiseCanExecuteChanged()
    {
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
