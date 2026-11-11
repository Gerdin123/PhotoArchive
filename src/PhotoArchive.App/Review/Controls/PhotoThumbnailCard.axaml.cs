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
        BadgeTextBlock.Text = string.Empty;
        BadgeBorder.IsVisible = false;
        ResetBadgeClasses();
        TagsTextBlock.Text = string.Empty;
        TagsTextBlock.IsVisible = false;

        if (Photo is null)
        {
            PlaceholderText.Text = "No preview";
            return;
        }

        PlaceholderText.Text = Photo.MediaKind == MediaKind.SupportedVideo ? "Video" : "No preview";
        DisplayNameTextBlock.Text = Photo.DisplayName;
        DisplayDateTextBlock.Text = BuildMetadataLine(Photo);
        BadgeTextBlock.Text = BuildBadgeText(Photo);
        BadgeBorder.IsVisible = true;
        ApplyBadgeClasses(Photo);
        TagsTextBlock.Text = string.IsNullOrWhiteSpace(Photo.Tags) ? "No tags" : Photo.Tags;
        TagsTextBlock.IsVisible = true;
        Bitmap? bitmap = PhotoPreviewControls.LoadPreviewBitmap(Photo, decodeWidth: 260);
        if (bitmap is null)
        {
            return;
        }

        PreviewImage.Source = bitmap;
        PreviewImage.IsVisible = true;
        PlaceholderText.IsVisible = false;
    }

    private static string BuildMetadataLine(ReviewPhoto photo)
    {
        var media = photo.MediaKind == MediaKind.SupportedVideo ? "Video" : "Image";
        if (photo.InferredTakenDate is null)
        {
            return $"Unknown date - {photo.Status}";
        }

        return $"{photo.DisplayDate} - {photo.DateConfidence} confidence - {media}";
    }

    private static string BuildBadgeText(ReviewPhoto photo)
    {
        if (photo.MediaKind == MediaKind.Duplicate || photo.Status == ArchiveFileStatus.Duplicate)
        {
            return "Duplicate";
        }

        if (photo.DateConfidence is DateConfidence.Unknown)
        {
            return "Unknown";
        }

        if (photo.DateConfidence is DateConfidence.Low)
        {
            return "Low date";
        }

        if (photo.Status is ArchiveFileStatus.NeedsReview)
        {
            return "Needs review";
        }

        return photo.Status.ToString();
    }

    private void ApplyBadgeClasses(ReviewPhoto photo)
    {
        if (photo.Status is ArchiveFileStatus.Processed && photo.DateConfidence is DateConfidence.High or DateConfidence.Medium)
        {
            BadgeBorder.Classes.Add("ok");
        }
        else if (photo.DateConfidence is DateConfidence.Unknown || photo.MediaKind is MediaKind.Unknown)
        {
            BadgeBorder.Classes.Add("danger");
            CardBorder.Classes.Add("needsReview");
        }
        else if (photo.Status is ArchiveFileStatus.NeedsReview || photo.DateConfidence is DateConfidence.Low)
        {
            BadgeBorder.Classes.Add("warn");
            CardBorder.Classes.Add("needsReview");
        }
    }

    private void ResetBadgeClasses()
    {
        BadgeBorder.Classes.Remove("ok");
        BadgeBorder.Classes.Remove("warn");
        BadgeBorder.Classes.Remove("danger");
        CardBorder.Classes.Remove("needsReview");
    }

}
