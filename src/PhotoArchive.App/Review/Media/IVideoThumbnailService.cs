namespace PhotoArchive.App.Review;

public interface IVideoThumbnailService
{
    Task<ThumbnailAnalysis> CreateThumbnailWithAnalysisAsync(
        string sourcePath,
        string outputPath,
        CancellationToken cancellationToken = default);
}
