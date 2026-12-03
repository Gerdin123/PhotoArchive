using PhotoArchive.App.Review;

namespace PhotoArchive.App.Tests;

public sealed class ImageInspectionViewportTests
{
    [Fact]
    public void Fit_centers_the_image_and_requests_viewport_sized_pixels()
    {
        var viewport = new ImageInspectionViewport();
        viewport.Resize(600, 400, 1);
        viewport.SetImage(12_000, 4_000);

        Assert.Equal(new ImageViewTransform(0, 100, 0.05), viewport.Transform);
        Assert.Equal(new ImageInspectionRequest(new ImagePixelRegion(0, 0, 12_000, 4_000), 600, 200), viewport.GetRequest());
    }

    [Fact]
    public void Actual_size_matches_physical_pixels_and_panning_clamps_to_the_image()
    {
        var viewport = new ImageInspectionViewport();
        viewport.Resize(600, 400, 1.5);
        viewport.SetImage(12_000, 4_000);
        viewport.ActualSize();
        viewport.Pan(-100_000, -100_000);

        Assert.Equal(1, viewport.PhysicalScale, precision: 6);
        var request = Assert.IsType<ImageInspectionRequest>(viewport.GetRequest());
        Assert.Equal(12_000, request.Region.X + request.Region.Width);
        Assert.Equal(4_000, request.Region.Y + request.Region.Height);
        Assert.Equal(request.Region.Width, request.OutputWidth);
        Assert.Equal(request.Region.Height, request.OutputHeight);
    }

    [Fact]
    public void Wheel_zoom_keeps_the_source_pixel_under_the_pointer()
    {
        var viewport = new ImageInspectionViewport();
        viewport.Resize(700, 500, 1);
        viewport.SetImage(4000, 3000);
        viewport.ActualSize();
        var before = viewport.Transform;
        viewport.ZoomAt(2, 170, 120);
        var after = viewport.Transform;

        Assert.Equal((170 - before.X) / before.Scale, (170 - after.X) / after.Scale, precision: 6);
        Assert.Equal((120 - before.Y) / before.Scale, (120 - after.Y) / after.Scale, precision: 6);
    }

    [Fact]
    public void A_huge_viewport_requests_a_bounded_frame()
    {
        var viewport = new ImageInspectionViewport();
        viewport.Resize(10_000, 10_000, 1);
        viewport.SetImage(20_000, 20_000);
        viewport.ActualSize();

        var request = Assert.IsType<ImageInspectionRequest>(viewport.GetRequest());
        Assert.Equal(10_000, request.Region.Width);
        Assert.Equal(10_000, request.Region.Height);
        Assert.InRange((long)request.OutputWidth * request.OutputHeight, 1, 8_388_608);
    }
}
