using System.Text.Json;
using PhotoArchive.App.Review;
using PhotoArchive.Core;
using PhotoArchive.Infrastructure;
using Velopack;
using Velopack.Sources;

namespace PhotoArchive.App.Diagnostics;

/// <summary>Explicit local-feed verification; never starts the GUI or opens user archives/settings.</summary>
internal static class InstalledUpdateVerifier
{
    public static async Task<int> RunAsync(string feedDirectory, string reportPath, string expectedVersion)
    {
        try
        {
            var report = ValidateReportPath(reportPath);
            var feed = Path.GetFullPath(feedDirectory);
            if (!Directory.Exists(feed)) throw new DirectoryNotFoundException("Local verification feed is missing.");
            var service = Create(feed);
            if (!service.IsInstalled || service.InstalledVersion != ApplicationVersion.Current)
                throw new InvalidOperationException("Verification requires a consistently versioned installed application.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var version = await service.CheckAsync(timeout.Token);
            if (version != expectedVersion) throw new InvalidOperationException("Local feed returned an unexpected update version.");
            await service.DownloadAsync(version, new Progress<int>(), timeout.Token);
            if (!ArchiveActivityCoordinator.Current.TryBeginUpdate(out var lease))
                throw new InvalidOperationException("Archive work is active; installation was deferred.");
            using (lease)
            {
                WriteNew(report + ".prepared.json", new { SchemaVersion = 1, BeforeVersion = ApplicationVersion.Current, TargetVersion = version,
                    PackageVersion = service.InstalledVersion, LocalFeed = feed, ConfirmedLocalVerification = true });
                service.ApplyAndRestart(version, ["--verify-update-completed", report, version]);
                throw new InvalidOperationException("The update restart did not exit the original process.");
            }
        }
        catch (Exception error)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { Success = false, Error = error.Message }));
            return 1;
        }
    }

    public static int Complete(string reportPath, string expectedVersion)
    {
        try
        {
            var report = ValidateReportPath(reportPath);
            var service = Create(AppContext.BaseDirectory);
            if (!service.IsInstalled || ApplicationVersion.Current != expectedVersion || service.InstalledVersion != expectedVersion)
                throw new InvalidOperationException("Restart did not run the expected installed assembly and package version.");
            var prepared = report + ".prepared.json";
            if (!File.Exists(prepared) || new FileInfo(prepared).Length > 65536) throw new InvalidDataException("The verification preparation record is missing or invalid.");
            using var document = JsonDocument.Parse(File.ReadAllBytes(prepared));
            if (document.RootElement.GetProperty("TargetVersion").GetString() != expectedVersion)
                throw new InvalidDataException("The restarted version differs from the prepared update.");
            WriteNew(report, new { Success = true, Version = ApplicationVersion.Current, PackageVersion = service.InstalledVersion,
                BeforeVersion = document.RootElement.GetProperty("BeforeVersion").GetString(), LocalUpdateAndRestartPassed = true });
            return 0;
        }
        catch (Exception error)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { Success = false, Error = error.Message }));
            return 1;
        }
    }

    private static VelopackUpdateService Create(string directory) => new(new UpdateManager(new SimpleFileSource(new DirectoryInfo(directory)), new UpdateOptions { AllowVersionDowngrade = false }));

    private static string ValidateReportPath(string path)
    {
        var full = Path.GetFullPath(path);
        ApplicationStoragePaths.RequireOutsideInstallation(full);
        if (File.Exists(full) || !Directory.Exists(Path.GetDirectoryName(full))) throw new IOException("Supply a new verification report path in an existing scratch directory.");
        return full;
    }

    private static void WriteNew<T>(string path, T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, new JsonSerializerOptions { WriteIndented = true });
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes);
        output.Flush(flushToDisk: true);
    }
}
