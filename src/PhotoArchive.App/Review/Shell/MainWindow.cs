using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace PhotoArchive.App.Review;

public sealed partial class MainWindow : Window, INotifyPropertyChanged
{
    private PhotoReviewRepository repository;
    private string databasePath;
    private HomePage? homePage;
    private ReviewPhoto? selectedPhoto;
    private string statusMessage = string.Empty;
    private string selectedThemeOption = "Light";
    private readonly DirectorySetupSettingsStore settingsStore = DirectorySetupSettingsStore.Default;

    public new event PropertyChangedEventHandler? PropertyChanged;

    public MainWindow()
        : this(DirectorySetupDefaults.GetFallbackDatabasePath())
    {
    }

    public MainWindow(string databasePath)
    {
        InitializeComponent();
        this.databasePath = databasePath;
        repository = new PhotoReviewRepository(databasePath);
        Settings = new ApplicationSettingsViewModel(settingsStore);
        LanguageSettings = new Localization.LanguageSettingsViewModel(settingsStore);

        ShowSetupCommand = new RelayCommand(_ => ShowSetupView());
        ShowHomeCommand = new AsyncRelayCommand(_ => ShowHomeViewAsync());
        ShowEditCommand = new AsyncRelayCommand(_ => ShowEditViewAsync(selectedPhoto));
        ShowAboutCommand = new AsyncRelayCommand(_ => new AboutWindow().ShowDialog(this));
        ShowUpdatesCommand = new AsyncRelayCommand(_ => new UpdatesWindow(new UpdatesViewModel(
            VelopackUpdateService.Create(), Activities, ["--db", this.databasePath])).ShowDialog(this), trackArchiveActivity: false);
        DataContext = this;
        ShowSetupView();
    }

    public ICommand ShowSetupCommand { get; }
    public ICommand ShowHomeCommand { get; }
    public ICommand ShowEditCommand { get; }
    public ICommand ShowAboutCommand { get; }
    public ICommand ShowUpdatesCommand { get; }
    public ArchiveActivityCoordinator Activities => ArchiveActivityCoordinator.Current;
    public string ProductName => Core.ProductIdentity.Name;
    public ApplicationSettingsViewModel Settings { get; }
    public Localization.LanguageSettingsViewModel LanguageSettings { get; }
    public IReadOnlyList<string> ThemeOptions { get; } = ["Light", "Dark"];

    public string SelectedThemeOption
    {
        get => selectedThemeOption;
        set
        {
            if (SetProperty(ref selectedThemeOption, value))
            {
                Avalonia.Application.Current!.RequestedThemeVariant = value == "Dark"
                    ? ThemeVariant.Dark
                    : ThemeVariant.Light;
            }
        }
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set
        {
            statusMessage = value;
            OnPropertyChanged();
        }
    }

    private void ShowSetupView()
    {
        ViewHost.Content = new SetupPage(databasePath, OnDirectoryOpenedAsync, SetStatus, settingsStore);
    }

    private async Task OnDirectoryOpenedAsync(DirectorySetupResult result)
    {
        databasePath = result.DatabasePath;
        repository = new PhotoReviewRepository(result.DatabasePath);
        homePage = null;
        await ShowHomeViewAsync();
    }

    private async Task ShowHomeViewAsync()
    {
        if (homePage is null)
        {
            homePage = new HomePage(
                repository,
                SetStatus,
                photo => selectedPhoto = photo,
                ShowEditViewAsync,
                Settings);
            ViewHost.Content = homePage;
            await homePage.InitializeAsync();
            return;
        }

        ViewHost.Content = homePage;
        await homePage.RefreshAsync();
    }

    private async Task ShowEditViewAsync(ReviewPhoto? photo)
    {
        if (photo is null)
        {
            SetStatus("Select an image first.");
            return;
        }

        selectedPhoto = photo;
        var editPage = new EditPage(
            repository,
            photo,
            homePage?.CurrentPhotos ?? [],
            SetStatus,
            ShowHomeViewAsync);
        ViewHost.Content = editPage;
        await editPage.InitializeAsync();
    }

    private void SetStatus(string message)
    {
        StatusMessage = message;
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        });
    }

}
