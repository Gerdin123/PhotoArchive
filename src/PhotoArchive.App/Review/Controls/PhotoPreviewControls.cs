using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PhotoArchive.App.Diagnostics;
using PhotoArchive.Core.Domain;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace PhotoArchive.App.Review;

public static class PhotoPreviewControls
{
    public static Bitmap? LoadPreviewBitmap(ReviewPhoto photo, int decodeWidth)
    {
        var hasThumbnail = !string.IsNullOrWhiteSpace(photo.ThumbnailPath) && File.Exists(photo.ThumbnailPath);
        var path = hasThumbnail ? photo.ThumbnailPath! : photo.CurrentPath ?? photo.OriginalPath;
        if (!File.Exists(path) || (!hasThumbnail && photo.MediaKind is not MediaKind.SupportedImage))
        {
            return null;
        }

        try
        {
            return LoadBitmap(path);
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or NullReferenceException
            or ArgumentException
            or InvalidOperationException)
        {
            AppLog.Current.Warning(nameof(PhotoPreviewControls), $"Could not decode preview image '{path}': {ex.Message}");
            return null;
        }
    }

    private static Bitmap LoadBitmap(string path)
    {
        using var skBitmap = OrientedImageDecoder.Decode(path);
        return CreateWriteableBitmap(skBitmap);
    }

    private static WriteableBitmap CreateWriteableBitmap(SKBitmap source)
    {
        using var converted = new SKBitmap(new SKImageInfo(
            source.Width,
            source.Height,
            SKColorType.Bgra8888,
            SKAlphaType.Premul));
        using (var canvas = new SKCanvas(converted))
        {
            canvas.DrawBitmap(source, 0, 0);
            canvas.Flush();
        }

        var bitmap = new WriteableBitmap(
            new PixelSize(converted.Width, converted.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);
        using var frameBuffer = bitmap.Lock();
        var bytes = converted.GetPixelSpan().ToArray();
        Marshal.Copy(bytes, 0, frameBuffer.Address, Math.Min(bytes.Length, frameBuffer.RowBytes * converted.Height));
        return bitmap;
    }

}
