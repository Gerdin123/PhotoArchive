using PhotoArchive.App.Diagnostics;
using PhotoArchive.App.Review;

namespace PhotoArchive.App.Localization;

public sealed record LanguageOption(string Code, string Name);

public sealed class LanguageSettingsViewModel : ObservableViewModel
{
    private readonly DirectorySetupSettingsStore store;
    private readonly LanguageStore languageStore;
    private string feedback = string.Empty;

    public LanguageSettingsViewModel(DirectorySetupSettingsStore store, LanguageStore? languageStore = null)
    {
        this.store = store;
        this.languageStore = languageStore ?? LanguageStore.Current;
        SubscribeToLanguageChanges(this.languageStore, this);
    }

    // Language names are written in their own language so either choice is recognizable.
    public IReadOnlyList<LanguageOption> Options { get; } = [new("en", "English"), new("sv", "Svenska")];
    public LanguageOption? Selected
    {
        get => Options.Single(option => option.Code == languageStore.Language);
        set
        {
            if (value is null || !Options.Contains(value) || value.Code == languageStore.Language) return;
            try
            {
                store.Update(settings => settings with { Language = value.Code });
                languageStore.SetLanguage(value.Code);
                feedback = string.Empty;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                feedback = "Language could not be saved. See the application log.";
                AppLog.Current.Error(nameof(LanguageSettingsViewModel), "Could not save the selected language.", error);
            }
            OnPropertyChanged(nameof(Selected));
            OnPropertyChanged(nameof(Feedback));
        }
    }

    public string Feedback => feedback;

    private static void SubscribeToLanguageChanges(LanguageStore source, LanguageSettingsViewModel target)
    {
        var weakTarget = new WeakReference<LanguageSettingsViewModel>(target);
        System.ComponentModel.PropertyChangedEventHandler? handler = null;
        handler = (_, _) =>
        {
            if (weakTarget.TryGetTarget(out var viewModel)) viewModel.OnPropertyChanged(nameof(Selected));
            else source.PropertyChanged -= handler;
        };
        source.PropertyChanged += handler;
    }
}
