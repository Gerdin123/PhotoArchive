namespace PhotoArchive.Infrastructure;

/// <summary>Windows sharing leases coordinate app/CLI work with replacement of their installed binaries.</summary>
public sealed class InstalledOperationGate(string? installationRoot)
{
    public const string FileName = ".photoarchive-operations.lock";
    public static InstalledOperationGate Current { get; } = new(FindInstallationRoot(AppContext.BaseDirectory));
    public bool IsInstalledLayout => installationRoot is not null;

    public static string? FindInstallationRoot(string programDirectory)
    {
        var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(programDirectory));
        var parent = Path.GetDirectoryName(current);
        return string.Equals(Path.GetFileName(current), "current", StringComparison.OrdinalIgnoreCase) && parent is not null &&
            File.Exists(Path.Combine(parent, "Update.exe")) ? parent : null;
    }

    public IDisposable AcquireWork()
    {
        if (installationRoot is null) return EmptyLease.Instance;
        var path = Path.Combine(installationRoot, FileName);
        ApplicationStoragePaths.RejectLinks(path);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read);
    }

    public bool TryAcquireUpdate(out IDisposable? lease)
    {
        if (installationRoot is null) { lease = EmptyLease.Instance; return true; }
        var path = Path.Combine(installationRoot, FileName);
        ApplicationStoragePaths.RejectLinks(path);
        try { lease = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { lease = null; return false; }
    }

    private sealed class EmptyLease : IDisposable
    {
        internal static readonly EmptyLease Instance = new();
        public void Dispose() { }
    }
}
