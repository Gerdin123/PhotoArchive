using PhotoArchive.Core;

namespace PhotoArchive.Infrastructure;

public static class ApplicationStoragePaths
{
    public static string GetUserDataRoot() => Path.Combine(LocalDataRoot(), ProductIdentity.UserDataDirectoryName);

    public static string GetDefaultInstallationRoot() => Path.Combine(LocalDataRoot(), ProductIdentity.InstallerPackageId);

    public static void RequireOutsideInstallation(string path, string? programDirectory = null, string? defaultInstallationRoot = null)
    {
        var program = Path.TrimEndingDirectorySeparator(Path.GetFullPath(programDirectory ?? AppContext.BaseDirectory));
        var installation = string.Equals(Path.GetFileName(program), "current", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(program)! : program;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (OperatingSystem.IsWindows() && (full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal) ||
            path[(Path.GetPathRoot(path)?.Length ?? 0)..].Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar).Split(Path.DirectorySeparatorChar).Any(segment =>
                segment is not ("." or "..") && (segment.EndsWith('.') || segment.EndsWith(' ') || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))))
            throw new InvalidDataException("Choose an unambiguous Windows database or archive path.");
        foreach (var forbidden in new[] { installation, defaultInstallationRoot ?? GetDefaultInstallationRoot() })
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(forbidden));
            var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase) || full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Choose a database or archive folder outside the program installation.");
        }
        RejectLinks(full);
    }

    internal static void RejectLinks(string path)
    {
        var ancestor = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(ancestor))
        {
            if (Path.Exists(ancestor) && (File.GetAttributes(ancestor) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Database and archive paths must not use symbolic links or junctions.");
            ancestor = Path.GetDirectoryName(ancestor);
        }
    }

    private static string LocalDataRoot()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrWhiteSpace(appData) ? Path.GetTempPath() : appData;
    }
}
