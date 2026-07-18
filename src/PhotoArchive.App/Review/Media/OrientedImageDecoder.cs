using SkiaSharp;

namespace PhotoArchive.App.Review;

public static class OrientedImageDecoder
{
    public static SKBitmap Decode(string path)
    {
        var (source, origin) = DecodeRaw(path);
        using (source)
        {
        return ApplyOrigin(source, origin);
        }
    }

    private static (SKBitmap Bitmap, SKEncodedOrigin Origin) DecodeRaw(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var codec = SKCodec.Create(stream);
            if (codec is null)
            {
                throw new NotSupportedException("The image decoder could not read this file.");
            }

            var bitmap = new SKBitmap(codec.Info);
            var result = codec.GetPixels(bitmap.Info, bitmap.GetPixels());
            if (result is not SKCodecResult.Success and not SKCodecResult.IncompleteInput)
            {
                bitmap.Dispose();
                throw new NotSupportedException($"The image decoder failed with result {result}.");
            }

            return (bitmap, codec.EncodedOrigin);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or InvalidOperationException)
        {
            throw new NotSupportedException("The image decoder could not read this file.", exception);
        }
    }

    private static SKBitmap ApplyOrigin(SKBitmap source, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.TopLeft)
        {
            return source.Copy();
        }

        var swapsAxes = origin is SKEncodedOrigin.LeftTop
            or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom
            or SKEncodedOrigin.LeftBottom;
        var width = swapsAxes ? source.Height : source.Width;
        var height = swapsAxes ? source.Width : source.Height;
        var oriented = new SKBitmap(width, height, source.ColorType, source.AlphaType);
        for (var y = 0; y < source.Height; y++)
        {
            for (var x = 0; x < source.Width; x++)
            {
                var (targetX, targetY) = MapPixel(origin, source.Width, source.Height, x, y);
                oriented.SetPixel(targetX, targetY, source.GetPixel(x, y));
            }
        }

        return oriented;
    }

    private static (int X, int Y) MapPixel(SKEncodedOrigin origin, int sourceWidth, int sourceHeight, int x, int y)
    {
        return origin switch
        {
            SKEncodedOrigin.TopRight => (sourceWidth - 1 - x, y),
            SKEncodedOrigin.BottomRight => (sourceWidth - 1 - x, sourceHeight - 1 - y),
            SKEncodedOrigin.BottomLeft => (x, sourceHeight - 1 - y),
            SKEncodedOrigin.LeftTop => (y, x),
            SKEncodedOrigin.RightTop => (sourceHeight - 1 - y, x),
            SKEncodedOrigin.RightBottom => (sourceHeight - 1 - y, sourceWidth - 1 - x),
            SKEncodedOrigin.LeftBottom => (y, sourceWidth - 1 - x),
            _ => (x, y)
        };
    }
}
