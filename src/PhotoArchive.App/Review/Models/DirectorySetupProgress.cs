namespace PhotoArchive.App.Review;

public sealed record DirectorySetupProgress(
    string Phase,
    string Message,
    int FilesFound,
    int FilesProcessed,
    int? TotalFiles,
    long? TotalBytes,
    double Percentage,
    TimeSpan Elapsed,
    TimeSpan? EstimatedRemaining)
{
    public static DirectorySetupProgress Create(
        string phase,
        string message,
        int filesFound,
        int filesProcessed,
        int? totalFiles,
        DateTimeOffset startedAtUtc,
        long? totalBytes = null)
    {
        var elapsed = DateTimeOffset.UtcNow - startedAtUtc;
        var percentage = totalFiles switch
        {
            > 0 => Math.Clamp(filesProcessed * 100d / totalFiles.Value, 0d, 100d),
            0 => 100d,
            _ => 0d
        };
        TimeSpan? eta = totalFiles switch
        {
            > 0 when filesProcessed >= totalFiles.Value => TimeSpan.Zero,
            0 => TimeSpan.Zero,
            > 0 when filesProcessed > 0 => TimeSpan.FromTicks((long)(elapsed.Ticks / (double)filesProcessed * (totalFiles.Value - filesProcessed))),
            _ => null
        };

        return new DirectorySetupProgress(
            phase,
            message,
            filesFound,
            filesProcessed,
            totalFiles,
            totalBytes,
            percentage,
            elapsed,
            eta);
    }
}
