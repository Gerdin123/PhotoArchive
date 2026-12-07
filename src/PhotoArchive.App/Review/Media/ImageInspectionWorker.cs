using System.Text.Json;
using ImageMagick;

namespace PhotoArchive.App.Review;

internal static class ImageInspectionWorker
{
    internal const string Argument = "--image-inspection-worker";
    internal const int Protocol = 1;
    internal const int MemoryLimitBytes = 768 * 1024 * 1024;
    private const ulong PixelCacheMemoryBytes = 64 * 1024 * 1024;
    private const ulong PixelCacheDiskBytes = 12L * 1024 * 1024 * 1024;

    public static int Run()
    {
        try
        {
            Console.InputEncoding = new System.Text.UTF8Encoding(false, true);
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            var sourcePath = ReadPath();
            var cachePath = ReadPath();
            MagickNET.SetTempDirectory(cachePath);
            ResourceLimits.Memory = PixelCacheMemoryBytes;
            var cacheDrive = new DriveInfo(Path.GetPathRoot(cachePath)!);
            ResourceLimits.Disk = Math.Min(PixelCacheDiskBytes, (ulong)cacheDrive.AvailableFreeSpace / 2);
            ResourceLimits.Thread = 2;
            ResourceLimits.MaxProfileSize = 16 * 1024 * 1024;

            using var image = OpenImage(sourcePath);
            image.AutoOrient();
            image.ColorSpace = ColorSpace.sRGB;
            var width = checked((int)image.Width);
            var height = checked((int)image.Height);
            using var output = new BinaryWriter(Console.OpenStandardOutput());
            output.Write(Protocol);
            output.Write(width);
            output.Write(height);
            output.Flush();

            while (Console.ReadLine() is { } line)
            {
                var request = JsonSerializer.Deserialize<ImageInspectionRequest>(line);
                var bytes = request.GetByteCount(width, height);
                var pixels = ReadPixels(image, request);
                if (pixels is null || pixels.Length != bytes)
                {
                    throw new InvalidDataException("The decoder returned an incomplete image region.");
                }

                output.Write(bytes);
                output.Write(pixels);
                output.Flush();
            }

            return 0;
        }
        catch (Exception error) when (error is MagickException or IOException or InvalidDataException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException or OverflowException or JsonException)
        {
            Console.Error.WriteLine(error.GetType().Name + ": " + error.Message);
            return 1;
        }
    }

    private static MagickImage OpenImage(string sourcePath)
    {
        using var source = File.OpenRead(sourcePath);
        return new MagickImage(source, new MagickReadSettings
        {
            Format = GetFormat(sourcePath),
            FrameIndex = 0,
            FrameCount = 1
        });
    }

    private static string ReadPath()
    {
        var path = JsonSerializer.Deserialize<string>(Console.ReadLine() ?? "null");
        return !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
            ? path : throw new InvalidDataException("The image inspection worker requires absolute paths.");
    }

    private static byte[]? ReadPixels(MagickImage image, ImageInspectionRequest request)
    {
        var region = request.Region;
        if (region.Width == request.OutputWidth && region.Height == request.OutputHeight)
        {
            using var pixels = image.GetPixels();
            return pixels.ToByteArray(region.X, region.Y, (uint)region.Width, (uint)region.Height, PixelMapping.BGRA);
        }

        using var area = image.CloneArea(region.X, region.Y, (uint)region.Width, (uint)region.Height);
        area.Resize(new MagickGeometry((uint)request.OutputWidth, (uint)request.OutputHeight) { IgnoreAspectRatio = true });
        using var reduced = area.GetPixels();
        return reduced.ToByteArray(PixelMapping.BGRA);
    }

    private static MagickFormat GetFormat(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => MagickFormat.Jpeg,
        ".png" => MagickFormat.Png,
        ".gif" => MagickFormat.Gif,
        ".bmp" => MagickFormat.Bmp,
        ".tif" or ".tiff" => MagickFormat.Tiff,
        ".webp" => MagickFormat.WebP,
        ".heic" or ".heif" => MagickFormat.Heic,
        _ => throw new NotSupportedException("The file extension is outside the supported image formats.")
    };
}
