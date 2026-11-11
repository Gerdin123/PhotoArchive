using Avalonia;
using Avalonia.Controls;
using PhotoArchive.App;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using SkiaSharp;

namespace PhotoArchive.IntegrationTests;

public sealed class PhotoPreviewControlsTests
{
    private static bool avaloniaInitialized;
    private static readonly object AvaloniaLock = new();

    [Fact]
    public async Task AvaloniaThumbnailService_reports_decoder_failures_without_null_reference()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-thumbnail-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var sourcePath = Path.Combine(root, "broken.jpg");
            var thumbnailPath = Path.Combine(root, "thumb.jpg");
            await File.WriteAllBytesAsync(sourcePath, new byte[] { 0xff, 0xd8, 0xff, 0x01 });

            var exception = await Assert.ThrowsAsync<NotSupportedException>(() =>
                new AvaloniaThumbnailService().CreateThumbnailAsync(sourcePath, thumbnailPath));

            Assert.DoesNotContain("NullReferenceException", exception.ToString());
            Assert.Contains("decoder", exception.Message);
            Assert.False(File.Exists(thumbnailPath));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AvaloniaThumbnailService_generates_thumbnail_and_visual_analysis_for_valid_images()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-thumbnail-valid-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var sourcePath = Path.Combine(root, "source.png");
            var thumbnailPath = Path.Combine(root, "thumbnail.jpg");
            WriteTestImage(sourcePath);

            var analysis = await new AvaloniaThumbnailService().CreateThumbnailWithAnalysisAsync(sourcePath, thumbnailPath);

            Assert.Equal(thumbnailPath, analysis.ThumbnailPath);
            Assert.True(File.Exists(thumbnailPath));
            Assert.Matches("^#[0-9A-F]{6}$", analysis.AverageColorHex);
            Assert.Matches("^[0-9A-F]{16}$", analysis.PerceptualHash);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LoadPreviewBitmap_returns_null_for_supported_image_that_decoder_rejects()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-preview-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var path = Path.Combine(root, "broken.jpg");
            await File.WriteAllBytesAsync(path, new byte[] { 0xff, 0xd8, 0xff, 0x01 });
            var photo = new ReviewPhoto(
                Id: Guid.NewGuid(),
                OriginalPath: path,
                CurrentPath: path,
                OriginalFileName: "broken.jpg",
                MediaKind: MediaKind.SupportedImage,
                Status: ArchiveFileStatus.Processed,
                Sha256Hash: "hash",
                ThumbnailPath: null,
                InferredTakenDate: null,
                DateConfidence: DateConfidence.Unknown,
                Title: null,
                Tags: string.Empty);

            var bitmap = PhotoPreviewControls.LoadPreviewBitmap(photo, decodeWidth: 180);

            Assert.Null(bitmap);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LoadPreviewBitmap_uses_generated_thumbnail_for_supported_video()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-video-preview-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var videoPath = Path.Combine(root, "clip.mp4");
            var thumbnailPath = Path.Combine(root, "clip-thumbnail.jpg");
            await File.WriteAllBytesAsync(videoPath, new byte[] { 0x00, 0x00, 0x00, 0x18 });
            WriteTestImage(thumbnailPath);
            var photo = new ReviewPhoto(
                Id: Guid.NewGuid(),
                OriginalPath: videoPath,
                CurrentPath: videoPath,
                OriginalFileName: "clip.mp4",
                MediaKind: MediaKind.SupportedVideo,
                Status: ArchiveFileStatus.Processed,
                Sha256Hash: "hash",
                ThumbnailPath: thumbnailPath,
                InferredTakenDate: null,
                DateConfidence: DateConfidence.Unknown,
                Title: null,
                Tags: string.Empty);

            EnsureAvaloniaInitialized();
            using var bitmap = PhotoPreviewControls.LoadPreviewBitmap(photo, decodeWidth: 180);

            Assert.NotNull(bitmap);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void PhotoThumbnailCard_shows_thumbnail_and_bound_text()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-card-preview-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var imagePath = Path.Combine(root, "photo.jpg");
            WriteTestImage(imagePath);
            EnsureAvaloniaInitialized();
            var photo = new ReviewPhoto(
                Id: Guid.NewGuid(),
                OriginalPath: imagePath,
                CurrentPath: imagePath,
                OriginalFileName: "photo.jpg",
                MediaKind: MediaKind.SupportedImage,
                Status: ArchiveFileStatus.Processed,
                Sha256Hash: "hash",
                ThumbnailPath: imagePath,
                InferredTakenDate: new DateTimeOffset(2020, 1, 2, 3, 4, 0, TimeSpan.Zero),
                DateConfidence: DateConfidence.High,
                Title: "Card title",
                Tags: "Family");

            var card = new PhotoThumbnailCard { Photo = photo };

            Assert.Contains(GetTextBlocks(card), text => text.Text == "Card title");
            Assert.Contains(GetTextBlocks(card), text => text.Text == "2020-01-02 03:04 - High confidence - Image");
            Assert.Contains(GetTextBlocks(card), text => text.Text == "Processed");
            Assert.Contains(GetTextBlocks(card), text => text.Text == "Family");
            Assert.Contains(GetImages(card), image => image.Source is not null && image.IsVisible);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void LoadPreviewBitmap_applies_exif_orientation()
    {
        var imagePath = Path.Combine(FindRepositoryRoot(), "tests", "SampleImages", "20220910 - 1.jpg");
        EnsureAvaloniaInitialized();
        var photo = new ReviewPhoto(
            Id: Guid.NewGuid(),
            OriginalPath: imagePath,
            CurrentPath: imagePath,
            OriginalFileName: Path.GetFileName(imagePath),
            MediaKind: MediaKind.SupportedImage,
            Status: ArchiveFileStatus.Processed,
            Sha256Hash: "hash",
            ThumbnailPath: null,
            InferredTakenDate: null,
            DateConfidence: DateConfidence.Unknown,
            Title: null,
            Tags: string.Empty);

        using var bitmap = PhotoPreviewControls.LoadPreviewBitmap(photo, decodeWidth: 1200);

        Assert.NotNull(bitmap);
        Assert.True(bitmap.PixelSize.Height > bitmap.PixelSize.Width);
    }

    private static void WriteTestImage(string path)
    {
        using var bitmap = new SKBitmap(8, 8);
        bitmap.Erase(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality: 90);
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }

    private static IReadOnlyList<TextBlock> GetTextBlocks(Control control)
    {
        var result = new List<TextBlock>();
        Collect(control, result);
        return result;
    }

    private static IReadOnlyList<Image> GetImages(Control control)
    {
        var result = new List<Image>();
        Collect(control, result);
        return result;
    }

    private static void Collect<TControl>(Control control, List<TControl> result)
        where TControl : Control
    {
        if (control is TControl match)
        {
            result.Add(match);
        }

        switch (control)
        {
            case Panel panel:
                foreach (var child in panel.Children.OfType<Control>())
                {
                    Collect(child, result);
                }

                break;
            case ContentControl { Content: Control content }:
                Collect(content, result);
                break;
            case Decorator { Child: Control child }:
                Collect(child, result);
                break;
        }
    }

    private static void EnsureAvaloniaInitialized()
    {
        lock (AvaloniaLock)
        {
            if (avaloniaInitialized || Application.Current is not null)
            {
                avaloniaInitialized = true;
                return;
            }

            try
            {
                AppBuilder.Configure<PhotoArchiveApplication>()
                    .UsePlatformDetect()
                    .SetupWithoutStarting();
            }
            catch (InvalidOperationException ex) when (
                ex.Message.Contains("Setup was already called", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("different thread owns", StringComparison.OrdinalIgnoreCase))
            {
                // Some UI smoke tests construct Avalonia controls before this helper runs.
                // In that case the dispatcher/platform is already established for the test process.
            }

            avaloniaInitialized = true;
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PhotoArchive.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not locate PhotoArchive.slnx.");
    }
}
