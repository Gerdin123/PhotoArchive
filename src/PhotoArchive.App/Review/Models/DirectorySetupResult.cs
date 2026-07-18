namespace PhotoArchive.App.Review;

public sealed record DirectorySetupResult(
    bool Preprocessed,
    int FileCount,
    int Images,
    int Videos,
    int Duplicates,
    int UnsupportedFiles,
    long TotalBytes,
    TimeSpan Elapsed,
    string DatabasePath,
    string OutputRoot,
    string Message)
{
    public int ImagesLeft => Images + Videos;
}
