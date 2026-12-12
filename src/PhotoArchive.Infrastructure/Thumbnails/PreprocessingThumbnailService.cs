using Microsoft.EntityFrameworkCore;
using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;
using PhotoArchive.Infrastructure.Persistence;
using SkiaSharp;

namespace PhotoArchive.Infrastructure.Thumbnails;

public sealed class PreprocessingThumbnailService
{
    private const int ThumbnailMaxEdge = 480;
    private const int AnalysisSize = 8;
    private const int VideoPosterWidth = 480;
    private const int VideoPosterHeight = 270;

    public async Task GenerateAsync(
        PhotoArchiveDbContext dbContext,
        string outputRoot,
        Action<ThumbnailGenerationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var supportedFiles = await dbContext.ArchiveFiles
            .Where(file => (file.MediaKind == MediaKind.SupportedImage || file.MediaKind == MediaKind.SupportedVideo)
                && file.Status != ArchiveFileStatus.Duplicate
                && file.Status != ArchiveFileStatus.Deleted
                && file.CurrentPath != null)
            .OrderBy(file => file.OriginalPath)
            .ToListAsync(cancellationToken);
        var supportedFileIds = supportedFiles.Select(file => file.Id).ToArray();
        var metadataByFileId = await dbContext.PhotoMetadata
            .Where(metadata => supportedFileIds.Contains(metadata.ArchiveFileId))
            .ToDictionaryAsync(metadata => metadata.ArchiveFileId, cancellationToken);
        var thumbnailRoot = Path.Combine(outputRoot, "Thumbnails");
        await ReuseExistingThumbnailsAsync(dbContext, supportedFiles, metadataByFileId, thumbnailRoot, cancellationToken);
        var candidates = supportedFiles
            .Where(file => !HasExistingThumbnail(file, thumbnailRoot))
            .ToList();

        var supportedFilesById = candidates.ToDictionary(file => file.Id);
        using var resources = new PreprocessingResources();
        var next = 0;
        while (next < candidates.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var jobs = new List<(Guid Id, string Source, string Destination, bool Video)>();
            var budget = resources.MemoryBudget;
            long reserved = 0;
            while (next < candidates.Count && jobs.Count < resources.Workers())
            {
                var candidate = candidates[next];
                var memory = candidate.MediaKind == MediaKind.SupportedVideo
                    ? 8L * 1024 * 1024 : EstimateDecodeMemory(candidate.CurrentPath!);
                if (memory > budget && jobs.Count == 0)
                {
                    await RecordThumbnailFailureAsync(dbContext, candidate.Id, candidate.CurrentPath!,
                        Path.Combine(thumbnailRoot, $"{candidate.Id:N}.jpg"),
                        "Estimated image decode exceeds the available thumbnail memory budget.", CancellationToken.None);
                    next++;
                    continue;
                }
                if (memory > budget - reserved) break;
                jobs.Add((candidate.Id, candidate.CurrentPath!, Path.Combine(thumbnailRoot, $"{candidate.Id:N}.jpg"),
                    candidate.MediaKind == MediaKind.SupportedVideo));
                reserved += memory;
                next++;
            }

            var results = new (ThumbnailGenerationAnalysis? Analysis, Exception? Error)[jobs.Count];
            // Finish and audit the bounded batch before observing cancellation.
            await Parallel.ForEachAsync(Enumerable.Range(0, jobs.Count),
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, jobs.Count) },
                (index, _) =>
                {
                    var job = jobs[index];
                    try
                    {
                        results[index] = (job.Video
                            ? CreateVideoPosterThumbnail(job.Source, job.Destination)
                            : CreateImageThumbnail(job.Source, job.Destination), null);
                    }
                    catch (Exception ex)
                    {
                        results[index] = (null, ex);
                    }
                    return ValueTask.CompletedTask;
                });
            for (var index = 0; index < jobs.Count; index++)
            {
                var job = jobs[index];
                var file = supportedFilesById[job.Id];
                var thumbnailPath = job.Destination;
                try
                {
                    if (results[index].Error is { } error) throw error;
                    var analysis = results[index].Analysis!;
                    file.ThumbnailPath = analysis.ThumbnailPath;
                    file.ThumbnailStatus = ThumbnailStatus.Generated;
                    if (metadataByFileId.TryGetValue(file.Id, out var metadata))
                    {
                        metadata.AverageColorHex = analysis.AverageColorHex;
                        metadata.PerceptualHash = analysis.PerceptualHash;
                        metadata.Width ??= analysis.Width;
                        metadata.Height ??= analysis.Height;
                    }

                    dbContext.OperationLogs.Add(new OperationLog
                    {
                        OperationType = "Thumbnail",
                        SourcePath = file.CurrentPath!,
                        DestinationPath = analysis.ThumbnailPath,
                        Result = "Generated"
                    });
                    await dbContext.SaveChangesAsync(CancellationToken.None);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    await RecordThumbnailFailureAsync(dbContext, file.Id, file.CurrentPath!, thumbnailPath, ex.Message, CancellationToken.None);
                }
            }
            progress?.Invoke(new ThumbnailGenerationProgress(next, candidates.Count, null));
        }

        progress?.Invoke(new ThumbnailGenerationProgress(candidates.Count, candidates.Count, null));
    }

    private static long EstimateDecodeMemory(string path)
    {
        const long overhead = 16L * 1024 * 1024;
        try
        {
            using var stream = File.OpenRead(path);
            using var codec = SKCodec.Create(stream);
            if (codec is not null)
                return overhead + (long)codec.Info.Width * codec.Info.Height * Math.Max(4, codec.Info.BytesPerPixel) * 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Generation records the read failure.
        }
        return overhead;
    }

    private static async Task ReuseExistingThumbnailsAsync(
        PhotoArchiveDbContext dbContext,
        IReadOnlyList<ArchiveFile> supportedFiles,
        IReadOnlyDictionary<Guid, PhotoMetadata> metadataByFileId,
        string thumbnailRoot,
        CancellationToken cancellationToken)
    {
        var changed = false;

        foreach (var file in supportedFiles)
        {
            var thumbnailPath = ResolveExistingThumbnailPath(file, thumbnailRoot);
            if (thumbnailPath is null)
            {
                continue;
            }

            if (file.ThumbnailStatus != ThumbnailStatus.Generated || file.ThumbnailPath != thumbnailPath)
            {
                file.ThumbnailPath = thumbnailPath;
                file.ThumbnailStatus = ThumbnailStatus.Generated;
                changed = true;
            }

            if (!metadataByFileId.TryGetValue(file.Id, out var metadata) || HasVisualMetadata(metadata))
            {
                continue;
            }

            try
            {
                using var bitmap = DecodeRaw(thumbnailPath).Bitmap;
                var analysis = AnalyzeBitmap(thumbnailPath, bitmap);
                metadata.AverageColorHex = analysis.AverageColorHex;
                metadata.PerceptualHash = analysis.PerceptualHash;
                metadata.Width ??= analysis.Width;
                metadata.Height ??= analysis.Height;
                changed = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _ = ex;
                // Existing thumbnails are enough to avoid regenerating source media.
            }
        }

        if (changed)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private static bool HasExistingThumbnail(ArchiveFile file, string thumbnailRoot)
    {
        return ResolveExistingThumbnailPath(file, thumbnailRoot) is not null;
    }

    private static string? ResolveExistingThumbnailPath(ArchiveFile file, string thumbnailRoot)
    {
        if (!string.IsNullOrWhiteSpace(file.ThumbnailPath) && File.Exists(file.ThumbnailPath))
        {
            return file.ThumbnailPath;
        }

        var deterministicPath = Path.Combine(thumbnailRoot, $"{file.Id:N}.jpg");
        return File.Exists(deterministicPath) ? deterministicPath : null;
    }

    private static bool HasVisualMetadata(PhotoMetadata metadata)
    {
        return !string.IsNullOrWhiteSpace(metadata.AverageColorHex)
            && !string.IsNullOrWhiteSpace(metadata.PerceptualHash)
            && metadata.Width is not null
            && metadata.Height is not null;
    }

    private static async Task RecordThumbnailFailureAsync(
        PhotoArchiveDbContext dbContext,
        Guid fileId,
        string sourcePath,
        string thumbnailPath,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        try
        {
            dbContext.ChangeTracker.Clear();
            var file = await dbContext.ArchiveFiles.SingleAsync(file => file.Id == fileId, cancellationToken);
            file.ThumbnailPath = null;
            file.ThumbnailStatus = ThumbnailStatus.Failed;
            dbContext.OperationLogs.Add(new OperationLog
            {
                OperationType = "Thumbnail",
                SourcePath = sourcePath,
                DestinationPath = thumbnailPath,
                Result = "Failed",
                ErrorMessage = errorMessage
            });
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine($"Could not persist thumbnail failure for '{sourcePath}': {ex.Message}");
        }
    }

    private static ThumbnailGenerationAnalysis CreateImageThumbnail(string sourcePath, string outputPath)
    {
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("Source image does not exist.", sourcePath);
        }

        var (decoded, origin) = DecodeRaw(sourcePath);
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
        WriteJpeg(thumbnail, outputPath, quality: 82);
        return AnalyzeBitmap(outputPath, thumbnail, orientedDimensions.Width, orientedDimensions.Height);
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
                throw new NotSupportedException("The image could not be decoded.");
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
            throw new NotSupportedException("The image could not be decoded.", exception);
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

    private static ThumbnailGenerationAnalysis CreateVideoPosterThumbnail(string sourcePath, string outputPath)
    {
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("Source video does not exist.", sourcePath);
        }

        using var bitmap = new SKBitmap(VideoPosterWidth, VideoPosterHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(26, 31, 38));

        using var bandPaint = new SKPaint { Color = new SKColor(44, 52, 63), IsAntialias = true };
        canvas.DrawRect(0, VideoPosterHeight - 54, VideoPosterWidth, 54, bandPaint);

        using var playPaint = new SKPaint { Color = new SKColor(238, 242, 247), IsAntialias = true };
        using var playPath = new SKPath();
        playPath.MoveTo(210, 92);
        playPath.LineTo(210, 178);
        playPath.LineTo(286, 135);
        playPath.Close();
        canvas.DrawPath(playPath, playPaint);

        using var textPaint = new SKPaint { Color = new SKColor(238, 242, 247), IsAntialias = true };
        using var font = new SKFont(SKTypeface.Default, 24);
        canvas.DrawText(Path.GetFileName(sourcePath), 24, VideoPosterHeight - 20, font, textPaint);
        canvas.Flush();

        WriteJpeg(bitmap, outputPath, quality: 86);
        return AnalyzeBitmap(outputPath, bitmap, VideoPosterWidth, VideoPosterHeight);
    }

    private static void WriteJpeg(SKBitmap bitmap, string outputPath, int quality)
    {
        var outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality)
            ?? throw new InvalidOperationException("The thumbnail encoder failed.");
        using var stream = File.Create(outputPath);
        data.SaveTo(stream);
    }

    private static ThumbnailGenerationAnalysis AnalyzeBitmap(
        string imagePath,
        SKBitmap source,
        int? width = null,
        int? height = null)
    {
        return new ThumbnailGenerationAnalysis(
            imagePath,
            CalculateAverageColorHex(source),
            CalculateAverageHash(source),
            width ?? source.Width,
            height ?? source.Height);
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

public sealed record ThumbnailGenerationProgress(
    int CompletedFiles,
    int TotalFiles,
    string? CurrentFileName);

public sealed record ThumbnailGenerationAnalysis(
    string ThumbnailPath,
    string AverageColorHex,
    string PerceptualHash,
    int? Width,
    int? Height);
