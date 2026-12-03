using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using PhotoArchive.Core.Domain;

namespace PhotoArchive.App.Review;

public sealed partial class PhotoListItem : UserControl
{
    public static readonly StyledProperty<ReviewPhoto?> PhotoProperty =
        AvaloniaProperty.Register<PhotoListItem, ReviewPhoto?>(nameof(Photo));

    public PhotoListItem()
    {
        InitializeComponent();
        PropertyChanged += (_, args) =>
        {
            if (args.Property == PhotoProperty)
            {
                LoadPhoto();
            }
        };
    }

    public ReviewPhoto? Photo
    {
        get => GetValue(PhotoProperty);
        set => SetValue(PhotoProperty, value);
    }

    private void LoadPhoto()
    {
        ItemRoot.DataContext = Photo is null ? null : new PhotoListItemModel(Photo);
        PreviewImage.Source = null;
        PreviewImage.IsVisible = false;
        PlaceholderText.IsVisible = true;

        if (Photo is null)
        {
            Localization.LocalizedText.Set(PlaceholderText, "No preview");
            return;
        }

        Localization.LocalizedText.Set(PlaceholderText, Photo.MediaKind == MediaKind.SupportedVideo ? "Video" : "No preview");
        Bitmap? bitmap = PhotoPreviewControls.LoadPreviewBitmap(Photo, decodeWidth: 180);
        if (bitmap is null)
        {
            return;
        }

        PreviewImage.Source = bitmap;
        PreviewImage.IsVisible = true;
        PlaceholderText.IsVisible = false;
    }

    private sealed record PhotoListItemModel(ReviewPhoto Photo)
    {
        public string DisplayDate => Photo.DisplayDate;
        public string StatusLine => $"{Photo.Status} | {Photo.DateConfidence}";
        public string? Tags => Photo.Tags;
        public string DisplayName => Photo.DisplayName;
    }
}
