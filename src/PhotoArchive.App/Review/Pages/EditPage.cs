using Avalonia.Controls;
using PhotoArchive.Core.Domain;
using System.ComponentModel;

namespace PhotoArchive.App.Review;

public sealed partial class EditPage : UserControl
{
    private readonly EditPageViewModel viewModel;
    private ReviewPreviewState? displayedPreview;
    private (int Mode, bool Metadata, bool Related)? appliedLayout;

    public EditPage()
        : this(
            new PhotoReviewRepository(DirectorySetupDefaults.GetFallbackDatabasePath()),
            CreateDesignPhoto(),
            [],
            _ => { },
            () => Task.CompletedTask)
    {
    }

    public EditPage(
        PhotoReviewRepository repository,
        ReviewPhoto photo,
        IReadOnlyList<ReviewPhoto> canonicalOptions,
        Action<string> setStatus,
        Func<Task> hiddenAsync)
    {
        InitializeComponent();
        viewModel = new EditPageViewModel(repository, photo, canonicalOptions, setStatus, hiddenAsync, ReleasePreviewAsync,
            () => LoadPreview(viewModel!.PreviewState));
        DataContext = viewModel;
        viewModel.PropertyChanged += ViewModelPropertyChanged;
        ApplyResponsiveLayout(1280);
        SizeChanged += (_, _) => ApplyResponsiveLayout(Bounds.Width);
    }

    public async Task InitializeAsync()
    {
        await viewModel.InitializeAsync();
    }

    private void ViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(EditPageViewModel.PreviewState))
        {
            LoadPreview(viewModel.PreviewState);
        }
        else if (args.PropertyName == nameof(EditPageViewModel.HasCollapsedPanels))
        {
            ApplyResponsiveLayout(Bounds.Width > 0 ? Bounds.Width : 1280);
        }
        else if (args.PropertyName == nameof(EditPageViewModel.IsTagManagerVisible))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (viewModel.IsTagManagerVisible) ArchiveTagManager.FindControl<ListBox>("ArchiveTagsList")?.Focus();
                else ManageTagsButton.Focus();
            });
        }
    }

    private void ApplyResponsiveLayout(double width)
    {
        var mode = width >= 1180 ? 2 : width >= 900 ? 1 : 0;
        var state = (mode, viewModel.IsMetadataExpanded, viewModel.IsRelatedExpanded);
        if (appliedLayout == state) return;
        appliedLayout = state;
        var anyPanels = state.Item2 || state.Item3;
        var bothPanels = state.Item2 && state.Item3;
        EditorPanels.IsVisible = anyPanels;
        LayoutSplitter.IsVisible = mode > 0 && anyPanels;
        EditScrollViewer.VerticalScrollBarVisibility = mode == 0
            ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
            : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        EditGrid.ColumnSpacing = mode > 0 && anyPanels ? 16 : 0;
        PreviewPanel.Height = mode == 0 ? 480 : double.NaN;
        Grid.SetColumn(MetadataPanel, 0);
        Grid.SetRow(MetadataPanel, 0);
        if (mode == 2 && bothPanels)
        {
            EditorPanels.ColumnDefinitions = new ColumnDefinitions("*,0.9*");
            EditorPanels.RowDefinitions = new RowDefinitions("*");
            Grid.SetColumn(RelatedPanel, 1);
            Grid.SetRow(RelatedPanel, 0);
        }
        else
        {
            EditorPanels.ColumnDefinitions = new ColumnDefinitions("*");
            EditorPanels.RowDefinitions = new RowDefinitions(bothPanels ? (mode == 0 ? "Auto,Auto" : "*,*") : "*");
            Grid.SetColumn(RelatedPanel, 0);
            Grid.SetRow(RelatedPanel, bothPanels ? 1 : 0);
        }

        EditGrid.ColumnDefinitions = new ColumnDefinitions(mode == 0 ? "*" : anyPanels ? (mode == 2 && bothPanels ? "*,6,720" : "*,6,380") : "*,0,0");
        EditGrid.RowDefinitions = new RowDefinitions(mode == 0 ? "Auto,Auto" : "*");
        Grid.SetColumn(PreviewPanel, 0);
        Grid.SetRow(PreviewPanel, 0);
        Grid.SetColumn(EditorPanels, mode == 0 ? 0 : 2);
        Grid.SetRow(EditorPanels, mode == 0 ? 1 : 0);
    }

    private void LoadPreview(ReviewPreviewState state)
    {
        if (displayedPreview == state
            || (state.Kind == ReviewPreviewKind.Image && PreviewContent.Content is PhotoInspectionControl current
                && current.SourcePath == state.Path))
        {
            return;
        }

        displayedPreview = state;
        if (state.Kind is ReviewPreviewKind.Video)
        {
            PreviewContent.Content = new VideoPlayerControl(state.Path, state.ThumbnailPath);
            return;
        }

        if (state.Kind is ReviewPreviewKind.Placeholder || state.Photo is null)
        {
            PreviewContent.Content = new PreviewPlaceholder(state.PlaceholderTitle, state.Path);
            return;
        }

        PreviewContent.Content = new PhotoInspectionControl(state.Path);
    }

    private async Task ReleasePreviewAsync()
    {
        if (PreviewContent.Content is VideoPlayerControl video) video.Dispose();
        if (PreviewContent.Content is PhotoInspectionControl image) await image.CloseAsync();
        PreviewContent.Content = null;
        displayedPreview = null;
    }

    private static ReviewPhoto CreateDesignPhoto()
    {
        return new ReviewPhoto(
            Guid.Empty,
            string.Empty,
            null,
            "photo.jpg",
            MediaKind.SupportedImage,
            ArchiveFileStatus.NeedsReview,
            null,
            null,
            null,
            DateConfidence.Unknown,
            null,
            string.Empty);
    }
}
