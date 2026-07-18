using Avalonia.Controls;
using PhotoArchive.Core.Domain;
using System.ComponentModel;

namespace PhotoArchive.App.Review;

public sealed partial class EditPage : UserControl
{
    private readonly EditPageViewModel viewModel;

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
        viewModel = new EditPageViewModel(repository, photo, canonicalOptions, setStatus, hiddenAsync);
        DataContext = viewModel;
        viewModel.PropertyChanged += ViewModelPropertyChanged;
        ApplyResponsiveLayout(wide: true);
        SizeChanged += (_, _) => ApplyResponsiveLayout(Bounds.Width >= 900);
    }

    public async Task InitializeAsync()
    {
        if (!await viewModel.InitializeAsync())
        {
            return;
        }

        LoadPreview(viewModel.PreviewState);
    }

    private void ViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(EditPageViewModel.PreviewState))
        {
            LoadPreview(viewModel.PreviewState);
        }
    }

    private void ApplyResponsiveLayout(bool wide)
    {
        if (wide)
        {
            EditGrid.ColumnDefinitions = new ColumnDefinitions("*,6,420");
            EditGrid.RowDefinitions = new RowDefinitions("*");
            LayoutSplitter.IsVisible = true;
            EditPane.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
            Grid.SetColumn(PreviewPanel, 0);
            Grid.SetRow(PreviewPanel, 0);
            Grid.SetColumn(LayoutSplitter, 1);
            Grid.SetRow(LayoutSplitter, 0);
            Grid.SetColumn(EditPane, 2);
            Grid.SetRow(EditPane, 0);
            return;
        }

        EditGrid.ColumnDefinitions = new ColumnDefinitions("*");
        EditGrid.RowDefinitions = new RowDefinitions("Auto,Auto");
        LayoutSplitter.IsVisible = false;
        EditPane.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        Grid.SetColumn(PreviewPanel, 0);
        Grid.SetRow(PreviewPanel, 0);
        Grid.SetColumn(EditPane, 0);
        Grid.SetRow(EditPane, 1);
    }

    private void LoadPreview(ReviewPreviewState state)
    {
        PreviewImage.Source = null;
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

        try
        {
            PreviewImage.Source = PhotoPreviewControls.LoadPreviewBitmap(state.Photo, decodeWidth: 1200);
            PreviewContent.Content = PreviewImage.Source is null
                ? new PreviewPlaceholder("Preview unavailable", state.Path)
                : PreviewImage;
        }
        catch
        {
            PreviewImage.Source = null;
            PreviewContent.Content = new PreviewPlaceholder("Preview unavailable", state.Path);
        }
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
