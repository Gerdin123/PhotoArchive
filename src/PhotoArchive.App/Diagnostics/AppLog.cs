namespace PhotoArchive.App.Diagnostics;

public static class AppLog
{
    public static IApplicationLogger Current { get; set; } =
        new FileApplicationLogger(GetDefaultLogDirectory());

    public static string GetDefaultLogDirectory()
    {
        return Path.Combine(PhotoArchive.Infrastructure.ApplicationStoragePaths.GetUserDataRoot(), "Logs");
    }
}
