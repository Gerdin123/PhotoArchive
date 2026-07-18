using Avalonia.Controls;

namespace PhotoArchive.App.Review;

public sealed partial class HomePage : UserControl
{
    private readonly HomePageViewModel viewModel;
    private readonly Action<string> setStatus;

    public HomePage()
        : this(new PhotoReviewRepository(DirectorySetupDefaults.GetFallbackDatabasePath()), _ => { }, _ => { }, _ => Task.CompletedTask)
    {
    }

    public HomePage(
        PhotoReviewRepository repository,
        Action<string> setStatus,
        Action<ReviewPhoto?> selectionChanged,
        Func<ReviewPhoto?, Task> editAsync)
    {
        InitializeComponent();
        this.setStatus = setStatus;
        viewModel = new HomePageViewModel(
            repository,
            selectionChanged,
            editAsync);
        DataContext = viewModel;
        StatusComboBox.ItemsSource = viewModel.StatusOptions;
        MediaTypeComboBox.ItemsSource = viewModel.MediaTypeOptions;
        SortComboBox.ItemsSource = viewModel.SortOptions;
    }

    public IReadOnlyList<ReviewPhoto> CurrentPhotos => viewModel.CurrentPhotos;
    public IReadOnlyList<PhotoCardItem> PhotoItems => viewModel.PhotoItems;
    public ReviewPhoto? SelectedPhoto => viewModel.SelectedPhoto;
    public bool AreAdvancedFiltersVisible => viewModel.AreAdvancedFiltersVisible;

    public async Task InitializeAsync()
    {
        await viewModel.InitializeAsync();
        RenderViewModelState();
    }

    public async Task RefreshAsync()
    {
        await viewModel.RefreshAsync();
        RenderViewModelState();
    }

    private void RenderViewModelState()
    {
        YearTextBox.SetValues(viewModel.AvailableYears);
        DecadeTextBox.SetValues(viewModel.AvailableDecades);
        setStatus(viewModel.PageText);
    }
}
