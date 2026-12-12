using PhotoArchive.Core.Preprocessing;
using SkiaSharp;

namespace PhotoArchive.App.Review;

public sealed record ThumbnailAnalysis(
    string ThumbnailPath,
    string AverageColorHex,
    string PerceptualHash,
    int? Width = null,
    int? Height = null);

public sealed class AvaloniaThumbnailService : IThumbnailService
{
    private const int ThumbnailMaxEdge = 480;
    private const int AnalysisSize = 8;

    public async Task<string> CreateThumbnailAsync(
        string sourcePath,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        var analysis = await CreateThumbnailWithAnalysisAsync(sourcePath, outputPath, cancellationToken);
        return analysis.ThumbnailPath;
    }

    private static readonly SemaphoreSlim DecoderSlot = new(1);

    public async Task<ThumbnailAnalysis> CreateThumbnailWithAnalysisAsync(
        string sourcePath,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("Source image does not exist.", sourcePath);
        }

        SKBitmap decoded;
        SKEncodedOrigin origin;
        try
        {
            (decoded, origin) = DecodeRaw(sourcePath);
        }
        catch (NotSupportedException)
        {
            await DecoderSlot.WaitAsync(cancellationToken);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                await using var session = await ImageInspectionSession.OpenAsync(sourcePath, timeout.Token);
                var size = CalculateThumbnailSize(session.Width, session.Height, ThumbnailMaxEdge);
                var region = new ImagePixelRegion(0, 0, session.Width, session.Height);
                var frame = await session.ReadAsync(new ImageInspectionRequest(region, size.Width, size.Height), timeout.Token);
                using var pixels = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
                System.Runtime.InteropServices.Marshal.Copy(frame.BgraPixels, 0, pixels.GetPixels(), frame.BgraPixels.Length);
                return SaveThumbnail(outputPath, pixels, session.Width, session.Height);
            }
            catch (EndOfStreamException ex)
            {
                throw new NotSupportedException("The image decoder could not read this file.", ex);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Timed out decoding the thumbnail.");
            }
            finally
            {
                DecoderSlot.Release();
            }
        }
        using (decoded)
        {
            if (decoded.Width <= 0 || decoded.Height <= 0)
            {
                throw new NotSupportedException("The image has invalid dimensions.");
            }

            var orientedDimensions = GetOrientedDimensions(origin, decoded.Width, decoded.Height);
            var thumbnailSize = CalculateThumbnailSize(orientedDimensions.Width, orientedDimensions.Height, ThumbnailMaxEdge);
            var rawThumbnailSize = SwapsAxes(origin)
                ? (Width: thumbnailSize.Height, Height: thumbnailSize.Width)
                : thumbnailSize;
            using var rawThumbnail = Resize(decoded, rawThumbnailSize.Width, rawThumbnailSize.Height);
            using var thumbnail = ApplyOrigin(rawThumbnail, origin);
            return SaveThumbnail(outputPath, thumbnail, orientedDimensions.Width, orientedDimensions.Height);
        }
    }

    private static ThumbnailAnalysis SaveThumbnail(string outputPath, SKBitmap thumbnail, int width, int height)
    {
        var outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        using var image = SKImage.FromBitmap(thumbnail);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality: 82)
            ?? throw new InvalidOperationException("The thumbnail encoder failed.");
        using (var stream = File.Create(outputPath))
        {
            data.SaveTo(stream);
        }

        return AnalyzeBitmap(outputPath, thumbnail, width, height);
    }

    public Task<ThumbnailAnalysis> AnalyzeExistingImageAsync(
        string imagePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var source = OrientedImageDecoder.Decode(imagePath);
        return Task.FromResult(AnalyzeBitmap(imagePath, source));
    }

    internal static long EstimateDecodeMemory(string path)
    {
        const long overhead = 16 * 1024 * 1024;
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var codec = SKCodec.Create(stream);
            var info = codec?.Info;
            if (info is { Width: > 0, Height: > 0 } dimensions)
            {
                // Reserve pixels and decoder working space. The native codec can allocate additional memory.
                return overhead + (long)Math.Min(long.MaxValue / 2d,
                    (double)dimensions.Width * dimensions.Height * Math.Max(4, dimensions.BytesPerPixel) * 2);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Generation records the actual read error.
        }

        return overhead;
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

        var swapsAxes = SwapsAxes(origin);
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

    private static bool SwapsAxes(SKEncodedOrigin origin)
    {
        return origin is SKEncodedOrigin.LeftTop
            or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom
            or SKEncodedOrigin.LeftBottom;
    }

    private static (int Width, int Height) GetOrientedDimensions(SKEncodedOrigin origin, int width, int height)
    {
        return SwapsAxes(origin) ? (height, width) : (width, height);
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

    private static ThumbnailAnalysis AnalyzeBitmap(
        string imagePath,
        SKBitmap source,
        int? width = null,
        int? height = null)
    {
        var averageColorHex = CalculateAverageColorHex(source);
        var perceptualHash = CalculateAverageHash(source);
        return new ThumbnailAnalysis(imagePath, averageColorHex, perceptualHash, width ?? source.Width, height ?? source.Height);
    }

    private static (int Width, int Height) CalculateThumbnailSize(int width, int height, int maxEdge)
    {
        var scale = Math.Min((double)maxEdge / width, (double)maxEdge / height);
        if (scale >= 1)
        {
            return (width, height);
        }

        return (
            Math.Max(1, (int)Math.Round(width * scale)),
            Math.Max(1, (int)Math.Round(height * scale)));
    }

    private static SKBitmap Resize(SKBitmap source, int width, int height)
    {
        if (source.Width == width && source.Height == height)
        {
            return source.Copy();
        }

        var resized = new SKBitmap(width, height, source.ColorType, source.AlphaType);
        using var canvas = new SKCanvas(resized);
        using var paint = new SKPaint { IsAntialias = true };
        canvas.DrawBitmap(source, new SKRect(0, 0, width, height), paint);
        canvas.Flush();
        return resized;
    }

    private static string CalculateAverageColorHex(SKBitmap source)
    {
        using var sample = Resize(source, Math.Min(32, source.Width), Math.Min(32, source.Height));
        long red = 0;
        long green = 0;
        long blue = 0;
        var count = sample.Width * sample.Height;
        for (var y = 0; y < sample.Height; y++)
        {
            for (var x = 0; x < sample.Width; x++)
            {
                var pixel = sample.GetPixel(x, y);
                red += pixel.Red;
                green += pixel.Green;
                blue += pixel.Blue;
            }
        }

        return $"#{red / count:X2}{green / count:X2}{blue / count:X2}";
    }

    private static string CalculateAverageHash(SKBitmap source)
    {
        using var sample = Resize(source, AnalysisSize, AnalysisSize);
        var values = new byte[AnalysisSize * AnalysisSize];
        var total = 0;
        var index = 0;
        for (var y = 0; y < AnalysisSize; y++)
        {
            for (var x = 0; x < AnalysisSize; x++)
            {
                var pixel = sample.GetPixel(x, y);
                var gray = (byte)((pixel.Red * 299 + pixel.Green * 587 + pixel.Blue * 114) / 1000);
                values[index++] = gray;
                total += gray;
            }
        }

        var average = total / values.Length;
        ulong hash = 0;
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] >= average)
            {
                hash |= 1UL << i;
            }
        }

        return hash.ToString("X16");
    }
}
