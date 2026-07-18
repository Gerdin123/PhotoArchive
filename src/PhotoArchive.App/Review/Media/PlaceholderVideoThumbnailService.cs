using SkiaSharp;

namespace PhotoArchive.App.Review;

public sealed class PlaceholderVideoThumbnailService : IVideoThumbnailService
{
    private const int Width = 480;
    private const int Height = 270;
    private readonly AvaloniaThumbnailService imageAnalyzer = new();

    public async Task<ThumbnailAnalysis> CreateThumbnailWithAnalysisAsync(
        string sourcePath,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("Source video does not exist.", sourcePath);
        }

        var outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        using var bitmap = new SKBitmap(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(26, 31, 38));

        using var bandPaint = new SKPaint
        {
            Color = new SKColor(44, 52, 63),
            IsAntialias = true
        };
        canvas.DrawRect(0, Height - 54, Width, 54, bandPaint);

        using var playPaint = new SKPaint
        {
            Color = new SKColor(238, 242, 247),
            IsAntialias = true
        };
        using var playPath = new SKPath();
        playPath.MoveTo(210, 92);
        playPath.LineTo(210, 178);
        playPath.LineTo(286, 135);
        playPath.Close();
        canvas.DrawPath(playPath, playPaint);

        using var textPaint = new SKPaint
        {
            Color = new SKColor(238, 242, 247),
            IsAntialias = true
        };
        using var font = new SKFont(SKTypeface.Default, 24);
        canvas.DrawText(Path.GetFileName(sourcePath), 24, Height - 20, font, textPaint);
        canvas.Flush();

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality: 86)
            ?? throw new NotSupportedException("The video placeholder thumbnail could not be encoded.");
        await using (var stream = File.Create(outputPath))
        {
            data.SaveTo(stream);
        }

        return await imageAnalyzer.AnalyzeExistingImageAsync(outputPath, cancellationToken);
    }
}
