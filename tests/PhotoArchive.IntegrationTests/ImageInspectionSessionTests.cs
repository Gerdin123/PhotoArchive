using System.Security.Cryptography;
using ImageMagick;
using PhotoArchive.App.Review;

namespace PhotoArchive.IntegrationTests;

public sealed class ImageInspectionSessionTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("photoarchive-image-inspection-tests-");

    [Theory]
    [InlineData("jpg", MagickFormat.Jpeg)]
    [InlineData("jpeg", MagickFormat.Jpeg)]
    [InlineData("png", MagickFormat.Png)]
    [InlineData("gif", MagickFormat.Gif)]
    [InlineData("bmp", MagickFormat.Bmp)]
    [InlineData("tif", MagickFormat.Tiff)]
    [InlineData("tiff", MagickFormat.Tiff)]
    [InlineData("webp", MagickFormat.WebP)]
    [InlineData("heic", MagickFormat.Heic)]
    [InlineData("heif", MagickFormat.Heic)]
    public async Task The_worker_reads_pixel_regions_for_each_supported_extension(string extension, MagickFormat format)
    {
        var path = WriteSolidImage(extension, format);
        var sourceHash = SHA256.HashData(await File.ReadAllBytesAsync(path));
        await using var session = await ImageInspectionSession.OpenAsync(path);
        Assert.Equal((32, 24), (session.Width, session.Height));

        var region = new ImageInspectionRequest(new ImagePixelRegion(11, 7, 4, 5), 4, 5);
        var frame = await session.ReadAsync(region);
        Assert.Equal(region, frame.Request);
        Assert.Equal(80, frame.BgraPixels.Length);
        AssertRed(frame.BgraPixels);
        Assert.Equal(sourceHash, SHA256.HashData(await File.ReadAllBytesAsync(path)));
    }

    [Fact]
    public async Task The_worker_applies_exif_orientation_once_before_selecting_regions()
    {
        var path = Path.Combine(root.FullName, "oriented.jpg");
        using (var image = new MagickImage(MagickColors.Red, 32, 16))
        {
            using var pixels = image.GetPixels();
            for (var y = 0; y < 16; y++)
            {
                for (var x = 16; x < 32; x++)
                {
                    pixels.SetPixel(x, y, [0, 0, 255]);
                }
            }

            image.Orientation = Orientation.RightTop;
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)6);
            image.SetProfile(exif);
            image.Write(path);
        }

        await using var session = await ImageInspectionSession.OpenAsync(path);
        Assert.Equal((16, 32), (session.Width, session.Height));
        AssertRed((await session.ReadAsync(new ImageInspectionRequest(new ImagePixelRegion(5, 3, 2, 2), 2, 2))).BgraPixels);
        var blue = await session.ReadAsync(new ImageInspectionRequest(new ImagePixelRegion(5, 25, 2, 2), 2, 2));
        Assert.InRange(blue.BgraPixels[0], 220, 255);
        Assert.InRange(blue.BgraPixels[2], 0, 40);
    }

    [Fact]
    public async Task Large_tiff_preserves_exact_edge_pixels_and_a_reduced_view()
    {
        var path = Path.Combine(root.FullName, "large.tiff");
        using (var image = new MagickImage(MagickColors.Red, 8000, 4000))
        {
            using var pixels = image.GetPixels();
            pixels.SetPixel(7999, 3999, [0, 0, 255]);
            image.Write(path);
        }

        string cacheDirectory;
        await using (var session = await ImageInspectionSession.OpenAsync(path))
        {
            cacheDirectory = session.CacheDirectoryPath;
            Assert.NotEmpty(Directory.EnumerateFiles(cacheDirectory));
            var overview = await session.ReadAsync(new ImageInspectionRequest(new ImagePixelRegion(0, 0, 8000, 4000), 120, 60));
            Assert.Equal(120 * 60 * 4, overview.BgraPixels.Length);
            AssertRed(overview.BgraPixels);

            var corner = await session.ReadAsync(new ImageInspectionRequest(new ImagePixelRegion(7999, 3999, 1, 1), 1, 1));
            Assert.Equal(new byte[] { 255, 0, 0, 255 }, corner.BgraPixels);
        }

        Assert.False(Directory.Exists(cacheDirectory));
    }

    [Fact]
    public async Task Large_heic_supports_full_detail_regions_from_the_disk_cache()
    {
        var path = Path.Combine(root.FullName, "large.heic");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "inspection-large.heic"), path);
        await using var session = await ImageInspectionSession.OpenAsync(path);
        Assert.Equal((8000, 4000), (session.Width, session.Height));
        Assert.NotEmpty(Directory.EnumerateFiles(session.CacheDirectoryPath));
        var frame = await session.ReadAsync(new ImageInspectionRequest(new ImagePixelRegion(7984, 3984, 4, 4), 4, 4));
        Assert.Equal(4 * 4 * 4, frame.BgraPixels.Length);
        Assert.InRange(frame.BgraPixels[0], 220, 255);
        Assert.InRange(frame.BgraPixels[2], 0, 40);
    }

    [Fact]
    public async Task Inspection_releases_the_source_path_for_review_resequencing()
    {
        var path = WriteSolidImage("png", MagickFormat.Png);
        await using var session = await ImageInspectionSession.OpenAsync(path);
        var movedPath = Path.Combine(root.FullName, "moved.png");
        File.Move(path, movedPath);
        var frame = await session.ReadAsync(new ImageInspectionRequest(new ImagePixelRegion(4, 4, 1, 1), 1, 1));
        AssertRed(frame.BgraPixels);
    }

    [Fact]
    public async Task Rejecting_an_invalid_region_does_not_corrupt_the_session()
    {
        await using var session = await ImageInspectionSession.OpenAsync(WriteSolidImage("png", MagickFormat.Png));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            session.ReadAsync(new ImageInspectionRequest(new ImagePixelRegion(31, 23, 3, 3), 3, 3)));

        var frame = await session.ReadAsync(new ImageInspectionRequest(new ImagePixelRegion(31, 23, 1, 1), 1, 1));
        AssertRed(frame.BgraPixels);
    }

    [Fact]
    public async Task A_corrupt_image_fails_without_affecting_the_next_image()
    {
        var corrupt = Path.Combine(root.FullName, "corrupt.jpg");
        await File.WriteAllTextAsync(corrupt, "invalid fixture");
        await Assert.ThrowsAnyAsync<IOException>(() => ImageInspectionSession.OpenAsync(corrupt));

        await using var session = await ImageInspectionSession.OpenAsync(WriteSolidImage("png", MagickFormat.Png));
        Assert.Equal(32, session.Width);
    }

    [Fact]
    public async Task Cancelling_a_worker_open_allows_the_next_photo_to_load()
    {
        var first = WriteSolidImage("jpg", MagickFormat.Jpeg);
        using var cancellation = new CancellationTokenSource();
        var opening = ImageInspectionSession.OpenAsync(first, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening);

        await using var replacement = await ImageInspectionSession.OpenAsync(WriteSolidImage("png", MagickFormat.Png));
        Assert.Equal(24, replacement.Height);
    }

    [Fact]
    public async Task Cancelling_a_queued_open_does_not_dispose_the_active_photo()
    {
        await using var active = await ImageInspectionSession.OpenAsync(WriteSolidImage("png", MagickFormat.Png));
        using var cancellation = new CancellationTokenSource();
        var queued = ImageInspectionSession.OpenAsync(WriteSolidImage("jpg", MagickFormat.Jpeg), cancellation.Token);
        Assert.False(queued.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        AssertRed((await active.ReadAsync(
            new ImageInspectionRequest(new ImagePixelRegion(3, 3, 1, 1), 1, 1))).BgraPixels);
    }

    [Fact]
    public async Task Closing_the_viewmodel_releases_the_worker_for_reopening()
    {
        var viewModel = new PhotoInspectionViewModel(WriteSolidImage("png", MagickFormat.Png));
        viewModel.Resize(16, 12, 1);
        var frames = new System.Threading.Channels.UnboundedChannelOptions { SingleReader = true, SingleWriter = true };
        var received = System.Threading.Channels.Channel.CreateUnbounded<ImageInspectionFrame>(frames);
        viewModel.FrameAvailable += frame => received.Writer.TryWrite(frame);
        try
        {
            await viewModel.OpenAsync();
            var overview = await received.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(16, overview.Request.OutputWidth);
            Assert.True(viewModel.IsReady);

            viewModel.ActualSizeCommand.Execute(null);
            var detail = await received.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(detail.Request.Region.Width, detail.Request.OutputWidth);
            AssertRed(detail.BgraPixels);

            await viewModel.CloseAsync();
            Assert.False(viewModel.IsReady);
            await viewModel.OpenAsync();
            await received.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(viewModel.IsReady);
        }
        finally
        {
            await viewModel.CloseAsync();
        }
    }

    private string WriteSolidImage(string extension, MagickFormat format)
    {
        var path = Path.Combine(root.FullName, $"fixture.{extension}");
        if (format == MagickFormat.Heic)
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "inspection-red.heic"), path);
        }
        else
        {
            using var image = new MagickImage(MagickColors.Red, 32, 24);
            image.Write(path, format);
        }

        return path;
    }

    private static void AssertRed(byte[] pixels)
    {
        Assert.InRange(pixels[0], 0, 40);
        Assert.InRange(pixels[1], 0, 40);
        Assert.InRange(pixels[2], 220, 255);
        Assert.Equal(255, pixels[3]);
    }

    public void Dispose() => root.Delete(recursive: true);
}
