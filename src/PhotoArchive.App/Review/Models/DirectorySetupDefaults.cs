namespace PhotoArchive.App.Review;

public static class DirectorySetupDefaults
{
    public const string DatabaseFileName = "photoarchive.db";

    public static DirectorySetupPaths FromInputRoot(string inputRoot)
    {
        var fullInputRoot = Path.GetFullPath(inputRoot);
        var cleanedRoot = Path.TrimEndingDirectorySeparator(fullInputRoot) + "cleaned";
        return new DirectorySetupPaths(
            InputRoot: fullInputRoot,
            OutputRoot: cleanedRoot,
            DatabasePath: Path.Combine(cleanedRoot, DatabaseFileName));
    }

    public static string GetFallbackDatabasePath()
    {
        return Path.Combine(PhotoArchive.Infrastructure.ApplicationStoragePaths.GetUserDataRoot(), DatabaseFileName);
    }
}

public sealed record DirectorySetupPaths(
    string InputRoot,
    string OutputRoot,
    string DatabasePath);
