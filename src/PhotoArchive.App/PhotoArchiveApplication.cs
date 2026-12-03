using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PhotoArchive.App.Diagnostics;
using PhotoArchive.App.Review;

namespace PhotoArchive.App;

public sealed class PhotoArchiveApplication : Application
{
    public override void Initialize()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            AppLog.Current.Error(
                "UnhandledException",
                $"Unhandled exception. IsTerminating={args.IsTerminating}.",
                args.ExceptionObject as Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Current.Error("UnobservedTaskException", "Unobserved task exception.", args.Exception);
        };
        AvaloniaXamlLoader.Load(this);
        var savedLanguage = DirectorySetupSettingsStore.Default.Load().Language;
        Localization.LanguageStore.Current.SetLanguage(Localization.LanguageStore.ResolveLanguage(savedLanguage, System.Globalization.CultureInfo.CurrentUICulture));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var databasePath = ResolveDatabasePath(desktop.Args ?? []);
            AppLog.Current.Info("PhotoArchiveApplication", $"Opening main window with database '{databasePath}'. Logs: '{AppLog.Current.LogDirectory}'.");
            desktop.MainWindow = new Review.MainWindow(databasePath);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static string ResolveDatabasePath(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i].Equals("--db", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                return Path.GetFullPath(args[i + 1]);
            }

            if (args[i].StartsWith("--db=", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetFullPath(args[i]["--db=".Length..]);
            }
        }

        return DirectorySetupDefaults.GetFallbackDatabasePath();
    }
}
