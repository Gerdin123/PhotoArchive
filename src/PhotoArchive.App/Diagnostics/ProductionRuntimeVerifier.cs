using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using ImageMagick;
using LibVLCSharp.Shared;
using Microsoft.Data.Sqlite;
using PhotoArchive.Core;
using PhotoArchive.Infrastructure.Metadata;
using PhotoArchive.App.Review;
using SkiaSharp;

namespace PhotoArchive.App.Diagnostics;

internal static class ProductionRuntimeVerifier
{
    public static async Task<int> RunAsync(string? videoPath)
    {
        try
        {
            var executable = ExifToolProcess.ResolveExecutable();
            if (!Path.IsPathFullyQualified(executable)) throw new InvalidOperationException("ExifTool is not bundled.");
            var startInfo = ExifToolProcess.CreateStartInfo();
            startInfo.ArgumentList.Add("-ver");
            using var tool = Process.Start(startInfo) ?? throw new InvalidOperationException("Cannot launch bundled ExifTool.");
            var stdout = tool.StandardOutput.ReadToEndAsync();
            var stderr = tool.StandardError.ReadToEndAsync();
            try { await Task.WhenAll(stdout, stderr, tool.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(15)); }
            catch { if (!tool.HasExited) { tool.Kill(true); await tool.WaitForExitAsync(); } throw; }
            if (tool.ExitCode != 0 || !string.IsNullOrWhiteSpace(await stderr)) throw new InvalidOperationException("Bundled ExifTool failed.");
            using var image = new MagickImage(MagickColors.Red, 2, 2);
            using var bitmap = SKBitmap.Decode(image.ToByteArray(MagickFormat.Png));
            if (bitmap is null || bitmap.Width != 2) throw new InvalidOperationException("Native image decoders failed.");
            await using var database = new SqliteConnection("Data Source=:memory:");
            await database.OpenAsync();
            await using var query = database.CreateCommand();
            query.CommandText = "SELECT sqlite_version()";
            var sqlite = Convert.ToString(await query.ExecuteScalarAsync());
            LibVlcInitializer.EnsureInitialized();
            using var vlc = new LibVLC("--quiet");
            int? audioTracks = null;
            if (videoPath is not null)
            {
                using var renderer = new LibVlcFrameRenderer(Path.GetFullPath(videoPath), 64, 64);
                var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                renderer.FrameReady += (_, _) => frame.TrySetResult();
                if (!renderer.Play()) throw new InvalidOperationException("Native video playback failed.");
                await frame.Task.WaitAsync(TimeSpan.FromSeconds(10));
                if (!renderer.CopyFrame().Where((_, index) => index % 4 < 3).Any(value => value != 0)) throw new InvalidOperationException("No decoded video pixels.");
                for (var attempt = 0; attempt < 80 && renderer.AudioTrackCount <= 0; attempt++) await Task.Delay(25);
                audioTracks = renderer.AudioTrackCount;
                if (audioTracks <= 0 || !renderer.AudioEnabled) throw new InvalidOperationException("Audio tracks unavailable.");
            }
            Console.WriteLine(JsonSerializer.Serialize(new { Success=true, Version=ApplicationVersion.Current,
                Runtime=RuntimeInformation.FrameworkDescription, ExifTool=(await stdout).Trim(), Sqlite=sqlite,
                ImagesDecoded=true, LibVlcLoaded=true, VideoDecoded=videoPath is not null, AudioTracks=audioTracks }));
            return 0;
        }
        catch (Exception error)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { Success=false, Error=error.Message }));
            return 1;
        }
    }
}
