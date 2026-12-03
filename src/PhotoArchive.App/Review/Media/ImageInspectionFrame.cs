namespace PhotoArchive.App.Review;

public readonly record struct ImagePixelRegion(int X, int Y, int Width, int Height);

public readonly record struct ImageInspectionRequest(ImagePixelRegion Region, int OutputWidth, int OutputHeight)
{
    internal const int MaximumFramePixels = 8_388_608;

    internal int GetByteCount(int imageWidth, int imageHeight)
    {
        if (Region.X < 0 || Region.Y < 0 || Region.Width <= 0 || Region.Height <= 0
            || Region.Width > imageWidth - Region.X || Region.Height > imageHeight - Region.Y
            || OutputWidth <= 0 || OutputHeight <= 0 || OutputWidth > Region.Width || OutputHeight > Region.Height
            || (long)OutputWidth * OutputHeight > MaximumFramePixels)
        {
            throw new InvalidDataException("The requested image region is outside the image or exceeds the frame size limit.");
        }

        return OutputWidth * OutputHeight * 4;
    }
}

public sealed record ImageInspectionFrame(ImageInspectionRequest Request, byte[] BgraPixels);
