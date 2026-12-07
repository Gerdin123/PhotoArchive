namespace PhotoArchive.App.Review;

public interface IApplicationUpdateService
{
    bool IsInstalled { get; }
    string? PendingVersion { get; }
    Task<string?> CheckAsync(CancellationToken cancellationToken);
    Task DownloadAsync(string version, IProgress<int> progress, CancellationToken cancellationToken);
    void ApplyAndRestart(string version, string[] restartArguments);
}
