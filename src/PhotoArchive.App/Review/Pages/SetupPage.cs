using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace PhotoArchive.App.Review;

public sealed partial class SetupPage : UserControl
{
    private readonly SetupPageViewModel viewModel;

    public SetupPage()
        : this(DirectorySetupDefaults.GetFallbackDatabasePath(), _ => Task.CompletedTask, _ => { })
    {
    }

    public SetupPage(
        string databasePath,
        Func<DirectorySetupResult, Task> openedAsync,
        Action<string> setStatus,
        DirectorySetupSettingsStore? settingsStore = null)
    {
        InitializeComponent();
        viewModel = new SetupPageViewModel(
            databasePath,
            settingsStore,
            openedAsync: openedAsync,
            setStatus: setStatus);
        viewModel.BrowseInputFolderCommand = new AsyncRelayCommand(_ => BrowseInputFolderAsync());
        viewModel.BrowseOutputFolderCommand = new AsyncRelayCommand(_ => BrowseOutputFolderAsync());
        viewModel.ChooseDatabasePathCommand = new AsyncRelayCommand(_ => ChooseDatabasePathAsync());
        DataContext = viewModel;
        SetupLanguagePicker.DataContext = new Localization.LanguageSettingsViewModel(settingsStore ?? DirectorySetupSettingsStore.Default);
        DetachedFromVisualTree += (_, _) => viewModel.CancelPreprocessing();
        OutputPathTextBox.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty)
            {
                ApplyTypedOutputFolder();
            }
        };
    }

    private async Task BrowseInputFolderAsync()
    {
        var storageProvider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storageProvider is null)
        {
            return;
        }

        var folders = await storageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Localization.LanguageStore.Current.Translate("Select original photo folder"),
            AllowMultiple = false
        });

        var selectedPath = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(selectedPath))
        {
            viewModel.ApplyInputFolder(selectedPath);
        }
    }

    private async Task BrowseOutputFolderAsync()
    {
        var storageProvider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storageProvider is null)
        {
            return;
        }

        var folders = await storageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Localization.LanguageStore.Current.Translate("Select cleaned output folder"),
            AllowMultiple = false
        });

        var selectedPath = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(selectedPath))
        {
            viewModel.ApplyOutputFolder(selectedPath);
        }
    }

    private async Task ChooseDatabasePathAsync()
    {
        var storageProvider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storageProvider is null)
        {
            return;
        }

        var file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localization.LanguageStore.Current.Translate("Choose PhotoArchive database"),
            SuggestedFileName = DirectorySetupDefaults.DatabaseFileName,
            DefaultExtension = "db",
            FileTypeChoices =
            [
                new FilePickerFileType(Localization.LanguageStore.Current.Translate("SQLite database"))
                {
                    Patterns = ["*.db", "*.sqlite", "*.sqlite3"]
                }
            ]
        });

        var selectedPath = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(selectedPath))
        {
            viewModel.ApplyDatabasePath(selectedPath);
        }
    }

    private void ApplyTypedOutputFolder()
    {
        try
        {
            viewModel.ApplyOutputFolder(OutputPathTextBox.Text ?? string.Empty);
            DatabasePathTextBox.Text = viewModel.DatabasePath;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Keep accepting partial user input; final validation happens when Start is pressed.
        }
    }

    private void ShowErrorStage(Exception exception)
    {
        viewModel.ShowErrorStage(exception);
    }
}
