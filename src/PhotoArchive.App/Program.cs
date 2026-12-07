using Avalonia;
using PhotoArchive.App.Diagnostics;
using PhotoArchive.App.Review;

namespace PhotoArchive.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--verify-workflows")
        {
            if (args is not [_, var scratchDirectory])
            {
                Console.Error.WriteLine("Usage: --verify-workflows <new-scratch-directory>");
                Environment.ExitCode = 2;
                return;
            }
            Environment.ExitCode = ProductionWorkflowVerifier.RunAsync(scratchDirectory).GetAwaiter().GetResult();
            return;
        }
        if (args.Length > 0 && args[0] == "--verify-runtime")
        {
            if (args.Length > 2)
            {
                Console.Error.WriteLine("Usage: --verify-runtime [copied-video-fixture]");
                Environment.ExitCode = 2;
                return;
            }
            Environment.ExitCode = ProductionRuntimeVerifier.RunAsync(args.Length == 2 ? args[1] : null).GetAwaiter().GetResult();
            return;
        }
        if (args is [ImageInspectionWorker.Argument])
        {
            Environment.ExitCode = ImageInspectionWorker.Run();
            return;
        }
        if (args is [ThumbnailDecodeWorker.Argument])
        {
            Environment.ExitCode = ThumbnailDecodeWorker.Run();
            return;
        }

        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();

        var completeUpdate = Array.IndexOf(args, "--verify-update-completed");
        if (completeUpdate >= 0)
        {
            if (args.Length < completeUpdate + 3) { Console.Error.WriteLine("Usage: --verify-update-completed <new-report> <expected-version>"); Environment.ExitCode = 2; return; }
            Environment.ExitCode = InstalledUpdateVerifier.Complete(args[completeUpdate + 1], args[completeUpdate + 2]);
            return;
        }
        var verifyUpdate = Array.IndexOf(args, "--verify-local-update");
        if (verifyUpdate >= 0)
        {
            if (args.Length < verifyUpdate + 4) { Console.Error.WriteLine("Usage: --verify-local-update <local-feed> <new-report> <expected-version>"); Environment.ExitCode = 2; return; }
            Environment.ExitCode = InstalledUpdateVerifier.RunAsync(args[verifyUpdate + 1], args[verifyUpdate + 2], args[verifyUpdate + 3]).GetAwaiter().GetResult();
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            AppLog.Current.Error("AppDomain", "Unhandled exception.", eventArgs.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
        {
            AppLog.Current.Error("TaskScheduler", "Unobserved task exception.", eventArgs.Exception);
            eventArgs.SetObserved();
        };

        try
        {
            AppLog.Current.Info("Program", "Starting PhotoArchive.");
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            AppLog.Current.Error("Program", "Fatal startup failure.", ex);
            throw;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<PhotoArchiveApplication>()
            .UsePlatformDetect()
            .LogToTrace();
    }
}
