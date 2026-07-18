using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using PhotoArchive.Core.Domain;

namespace PhotoArchive.App.Review;

public sealed partial class PhotoThumbnailCard : UserControl
{
    public static readonly StyledProperty<ReviewPhoto?> PhotoProperty =
        AvaloniaProperty.Register<PhotoThumbnailCard, ReviewPhoto?>(nameof(Photo));

    public PhotoThumbnailCard()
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
        PreviewImage.Source = null;
        PreviewImage.IsVisible = false;
        PlaceholderText.IsVisible = true;
        DisplayNameTextBlock.Text = string.Empty;
        DisplayDateTextBlock.Text = string.Empty;
        TagsTextBlock.Text = string.Empty;
        TagsTextBlock.IsVisible = false;

        if (Photo is null)
        {
            PlaceholderText.Text = "No preview";
            return;
        }

        PlaceholderText.Text = Photo.MediaKind == MediaKind.SupportedVideo ? "Video" : "No preview";
        DisplayNameTextBlock.Text = Photo.DisplayName;
        DisplayDateTextBlock.Text = Photo.DisplayDate;
        TagsTextBlock.Text = Photo.Tags;
        TagsTextBlock.IsVisible = !string.IsNullOrWhiteSpace(Photo.Tags);
        Bitmap? bitmap = PhotoPreviewControls.LoadPreviewBitmap(Photo, decodeWidth: 260);
        if (bitmap is null)
        {
            return;
        }

        PreviewImage.Source = bitmap;
        PreviewImage.IsVisible = true;
        PlaceholderText.IsVisible = false;
    }

}
