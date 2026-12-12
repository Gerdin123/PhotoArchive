using PhotoArchive.Core.Preprocessing;

namespace PhotoArchive.Infrastructure;

public sealed class FileSystemScanner : IFileScanner
{
    public IAsyncEnumerable<ScannedFile> ScanAsync(string inputRoot, CancellationToken cancellationToken = default)
        => ScanAsync(inputRoot, null, cancellationToken);

    public async IAsyncEnumerable<ScannedFile> ScanAsync(
        string inputRoot, string? excludedDirectory,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ApplicationStoragePaths.RejectLinks(inputRoot);
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(inputRoot));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        while (pending.TryPop(out var directory))
        {
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.Equals(entry.FullName, excludedDirectory, comparison)) continue;
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Input contains a symbolic link or junction: {entry.FullName}");
                if ((entry.Attributes & FileAttributes.Directory) != 0) pending.Push(entry.FullName);
                else files.Add(entry.FullName);
            }
        }
        files.Sort(StringComparer.OrdinalIgnoreCase);

        foreach (var path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = new FileInfo(path);
            yield return new ScannedFile(
                FullPath: info.FullName,
                OriginalFileName: info.Name,
                Extension: info.Extension,
                FileSizeBytes: info.Length);

            await Task.Yield();
        }
    }
}
