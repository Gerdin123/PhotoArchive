namespace PhotoArchive.App.Review;

public readonly record struct ImageViewTransform(double X, double Y, double Scale);

public sealed class ImageInspectionViewport
{
    private int imageWidth;
    private int imageHeight;
    private double viewWidth;
    private double viewHeight;
    private double displayDensity = 1;
    private bool fitted = true;

    public ImageViewTransform Transform { get; private set; } = new(0, 0, 1);
    public double PhysicalScale => Transform.Scale * displayDensity;
    private bool HasLayout => imageWidth > 0 && imageHeight > 0 && viewWidth > 0 && viewHeight > 0;
    private double FitScale => Math.Min(viewWidth / imageWidth, viewHeight / imageHeight);

    public void SetImage(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        imageWidth = width;
        imageHeight = height;
        Fit();
    }

    public void Resize(double width, double height, double density)
    {
        var centerX = (viewWidth / 2 - Transform.X) / Transform.Scale;
        var centerY = (viewHeight / 2 - Transform.Y) / Transform.Scale;
        var previousPhysicalScale = PhysicalScale;
        viewWidth = Math.Max(0, width);
        viewHeight = Math.Max(0, height);
        displayDensity = density > 0 ? density : 1;
        if (fitted)
        {
            Fit();
        }
        else if (HasLayout)
        {
            var scale = ClampScale(previousPhysicalScale / displayDensity);
            Apply(viewWidth / 2 - centerX * scale, viewHeight / 2 - centerY * scale, scale);
        }
    }

    public void Fit()
    {
        fitted = true;
        if (HasLayout)
        {
            Apply(0, 0, FitScale);
        }
    }

    public void ActualSize() => ZoomTo(1 / displayDensity, viewWidth / 2, viewHeight / 2);

    public void Zoom(double factor) => ZoomAt(factor, viewWidth / 2, viewHeight / 2);

    public void ZoomAt(double factor, double x, double y) => ZoomTo(Transform.Scale * factor, x, y);

    public void Pan(double deltaX, double deltaY)
    {
        if (HasLayout)
        {
            var previous = Transform;
            Apply(previous.X + deltaX, previous.Y + deltaY, previous.Scale);
            if (Transform != previous)
            {
                fitted = false;
            }
        }
    }

    public ImageInspectionRequest? GetRequest()
    {
        if (!HasLayout)
        {
            return null;
        }

        var (x, y, scale) = Transform;
        var left = (int)Math.Clamp(Math.Floor(-x / scale), 0, imageWidth - 1);
        var top = (int)Math.Clamp(Math.Floor(-y / scale), 0, imageHeight - 1);
        var right = (int)Math.Clamp(Math.Ceiling((viewWidth - x) / scale), left + 1, imageWidth);
        var bottom = (int)Math.Clamp(Math.Ceiling((viewHeight - y) / scale), top + 1, imageHeight);
        var region = new ImagePixelRegion(left, top, right - left, bottom - top);
        var ratio = Math.Min(1, PhysicalScale);
        var outputWidth = Math.Max(1, (int)Math.Round(region.Width * ratio));
        var outputHeight = Math.Max(1, (int)Math.Round(region.Height * ratio));
        if ((long)outputWidth * outputHeight > ImageInspectionRequest.MaximumFramePixels)
        {
            var reduction = Math.Sqrt(ImageInspectionRequest.MaximumFramePixels / ((double)outputWidth * outputHeight));
            outputWidth = Math.Max(1, (int)(outputWidth * reduction));
            outputHeight = Math.Max(1, (int)(outputHeight * reduction));
            if ((long)outputWidth * outputHeight > ImageInspectionRequest.MaximumFramePixels)
            {
                outputWidth = Math.Min(outputWidth, ImageInspectionRequest.MaximumFramePixels);
                outputHeight = Math.Max(1, ImageInspectionRequest.MaximumFramePixels / outputWidth);
            }
        }

        return new ImageInspectionRequest(region, outputWidth, outputHeight);
    }

    private void ZoomTo(double requestedScale, double anchorX, double anchorY)
    {
        if (!HasLayout)
        {
            return;
        }

        fitted = false;
        var previous = Transform;
        var scale = ClampScale(requestedScale);
        var sourceX = (anchorX - previous.X) / previous.Scale;
        var sourceY = (anchorY - previous.Y) / previous.Scale;
        Apply(anchorX - sourceX * scale, anchorY - sourceY * scale, scale);
    }

    private double ClampScale(double scale) =>
        Math.Clamp(scale, Math.Min(FitScale, 1 / displayDensity), Math.Max(FitScale, 8 / displayDensity));

    private void Apply(double x, double y, double scale)
    {
        Transform = new ImageViewTransform(
            ClampOffset(x, viewWidth, imageWidth * scale),
            ClampOffset(y, viewHeight, imageHeight * scale),
            scale);
    }

    private static double ClampOffset(double offset, double viewport, double image) =>
        image <= viewport ? (viewport - image) / 2 : Math.Clamp(offset, viewport - image, 0);
}
