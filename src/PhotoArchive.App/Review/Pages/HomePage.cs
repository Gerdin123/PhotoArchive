using Avalonia.Controls;
using Avalonia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.ComponentModel;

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
        Func<ReviewPhoto?, Task> editAsync,
        ApplicationSettingsViewModel? appearance = null)
    {
        InitializeComponent();
        this.setStatus = setStatus;
        viewModel = new HomePageViewModel(
            repository,
            selectionChanged,
            editAsync,
            appearance: appearance);
        DataContext = viewModel;
        StatusComboBox.ItemsSource = viewModel.StatusOptions;
        MediaTypeComboBox.ItemsSource = viewModel.MediaTypeOptions;
        SortComboBox.ItemsSource = viewModel.SortOptions;
        SizeChanged += (_, args) => viewModel.IsCompact = args.NewSize.Width is > 0 and <= 760;
        AttachedToVisualTree += (_, _) => viewModel.Appearance.PropertyChanged += KeepVisiblePhoto;
        DetachedFromVisualTree += (_, _) => viewModel.Appearance.PropertyChanged -= KeepVisiblePhoto;
    }

    public IReadOnlyList<ReviewPhoto> CurrentPhotos => viewModel.CurrentPhotos;
    public IReadOnlyList<PhotoCardItem> PhotoItems => viewModel.PhotoItems;
    public ReviewPhoto? SelectedPhoto => viewModel.SelectedPhoto;
    public bool AreAdvancedFiltersVisible => viewModel.AreAdvancedFiltersVisible;

    private void KeepVisiblePhoto(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ApplicationSettingsViewModel.IsFilterPanelExpanded))
            viewModel.NotifyFilterPanel();

        if (args.PropertyName != nameof(ApplicationSettingsViewModel.PhotoCardTransform))
            return;

        var anchor = HomeScroll.GetVisualDescendants().OfType<LayoutTransformControl>()
            .FirstOrDefault(card => card.Name == "ScaledPhotoCard"
                && card.TranslatePoint(default, HomeScroll) is { } position
                && position.Y < HomeScroll.Viewport.Height && position.Y + card.Bounds.Height > 0);
        if (anchor is not null)
            Dispatcher.UIThread.Post(() => anchor.BringIntoView(), DispatcherPriority.Loaded);
    }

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
