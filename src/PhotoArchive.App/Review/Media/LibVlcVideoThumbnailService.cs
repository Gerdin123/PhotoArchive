using PhotoArchive.Infrastructure.Thumbnails;

namespace PhotoArchive.App.Review;

public sealed class LibVlcVideoThumbnailService : IVideoThumbnailService
{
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

        using var renderer = new LibVlcVideoFrameExtractor(sourcePath);
        await renderer.SaveFrameAsync(outputPath, cancellationToken);
        return await imageAnalyzer.AnalyzeExistingImageAsync(outputPath, cancellationToken);
    }
}
