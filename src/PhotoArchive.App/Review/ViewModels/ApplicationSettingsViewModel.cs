using System.Windows.Input;
using PhotoArchive.App.Diagnostics;

namespace PhotoArchive.App.Review;

public sealed class ApplicationSettingsViewModel : ObservableViewModel
{
    private readonly DirectorySetupSettingsStore store;
    private decimal? externalTimeoutMinutes;
    private string feedback = string.Empty;

    public ApplicationSettingsViewModel(DirectorySetupSettingsStore store)
    {
        this.store = store;
        externalTimeoutMinutes = store.Load().ExternalPreprocessorTimeoutMinutes;
        SaveExternalTimeoutCommand = new RelayCommand(_ => SaveExternalTimeout());
        DismissRecoveryNoticeCommand = new RelayCommand(_ => store.DismissRecoveryNotice());
        SubscribeToRecovery(store, this);
    }

    public decimal? ExternalTimeoutMinutes
    {
        get => externalTimeoutMinutes;
        set
        {
            if (SetProperty(ref externalTimeoutMinutes, value))
            {
                Feedback = string.Empty;
            }
        }
    }

    public string Feedback
    {
        get => feedback;
        private set => SetProperty(ref feedback, value);
    }

    public ICommand SaveExternalTimeoutCommand { get; }
    public ICommand DismissRecoveryNoticeCommand { get; }
    public bool HasRecoveryNotice => store.HasRecoveryNotice;
    public string RecoveryNotice => store.RecoveryNotice;
    public string RecoveryLogText => string.IsNullOrEmpty(store.RecoveryLogDirectory)
        ? "Recovery details could not be written to a log."
        : $"Recovery log: {store.RecoveryLogDirectory}";

    private static void SubscribeToRecovery(DirectorySetupSettingsStore source, ApplicationSettingsViewModel target)
    {
        var weakTarget = new WeakReference<ApplicationSettingsViewModel>(target);
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (weakTarget.TryGetTarget(out var viewModel))
            {
                viewModel.OnPropertyChanged(nameof(HasRecoveryNotice));
                viewModel.OnPropertyChanged(nameof(RecoveryNotice));
                viewModel.OnPropertyChanged(nameof(RecoveryLogText));
            }
            else source.RecoveryNoticeChanged -= handler;
        };
        source.RecoveryNoticeChanged += handler;
    }

    private void SaveExternalTimeout()
    {
        if (ExternalTimeoutMinutes is not decimal minutes
            || !DirectorySetupSettings.IsValidExternalPreprocessorTimeout(minutes))
        {
            Feedback = ApplicationSettingsText.InvalidExternalTimeout;
            return;
        }

        try
        {
            store.Update(settings => settings with { ExternalPreprocessorTimeoutMinutes = (int)minutes });
            Feedback = ApplicationSettingsText.TimeoutSaved;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Current.Error(nameof(ApplicationSettingsViewModel), "Could not save the external preprocessor timeout.", error);
            Feedback = ApplicationSettingsText.TimeoutSaveFailed;
        }
    }
}

public static class ApplicationSettingsText
{
    public static string ExternalTimeout => "External preprocessor timeout (minutes)";
    public static string Save => "Save timeout";
    public static string InvalidExternalTimeout =>
        $"Enter a whole number from 1 to {DirectorySetupSettings.MaximumExternalPreprocessorTimeoutMinutes}.";
    public static string TimeoutSaved => "Timeout saved for the next preprocessing run.";
    public static string TimeoutSaveFailed => "The timeout could not be saved. See the application log.";
}
