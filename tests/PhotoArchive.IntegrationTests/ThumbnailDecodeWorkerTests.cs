using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using ImageMagick;
using PhotoArchive.App.Review;

namespace PhotoArchive.IntegrationTests;

public sealed class ThumbnailDecodeWorkerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Worker_orients_and_downsizes_pixels_releases_the_source_and_emits_only_a_bounded_binary_frame(bool rawUnicode)
    {
        var root = Directory.CreateTempSubdirectory("photoarchive-thumbnail-worker-");
        try
        {
            var path = Path.Combine(root.FullName, "Ångström 日本語.jpg");
            using (var image = new MagickImage(MagickColors.Red, 800, 400))
            {
                image.Orientation = Orientation.RightTop;
                var exif = new ExifProfile(); exif.SetValue(ExifTag.Orientation, (ushort)6); image.SetProfile(exif);
                image.Write(path);
            }
            var original = SHA256.HashData(await File.ReadAllBytesAsync(path));
            var result = await RunAsync(JsonSerializer.Serialize(path, new JsonSerializerOptions
            {
                Encoder = rawUnicode ? System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping : System.Text.Encodings.Web.JavaScriptEncoder.Default
            }));
            Assert.Equal(0, result.ExitCode);
            Assert.Empty(result.Error);
            using var reader = new BinaryReader(new MemoryStream(result.Bytes));
            Assert.Equal(ThumbnailDecodeWorker.Protocol, reader.ReadInt32());
            Assert.Equal(400, reader.ReadInt32()); Assert.Equal(800, reader.ReadInt32());
            Assert.Equal(240, reader.ReadInt32()); Assert.Equal(480, reader.ReadInt32());
            Assert.Equal(240 * 480 * 4, reader.ReadInt32());
            var pixels = reader.ReadBytes(240 * 480 * 4);
            Assert.InRange(pixels[2], 220, 255);
            Assert.Equal(reader.BaseStream.Length, reader.BaseStream.Position);
            Assert.Equal(original, SHA256.HashData(await File.ReadAllBytesAsync(path)));
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{broken")]
    [InlineData("\"relative.heic\"")]
    public async Task Invalid_requests_fail_without_image_output(string request)
    {
        var result = await RunAsync(request);
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Bytes);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    private static async Task<(int ExitCode, byte[] Bytes, string Error)> RunAsync(string request)
    {
        var start = new ProcessStartInfo(Path.ChangeExtension(typeof(ThumbnailDecodeWorker).Assembly.Location, ".exe"))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false), StandardErrorEncoding = new System.Text.UTF8Encoding(false)
        };
        start.ArgumentList.Add(ThumbnailDecodeWorker.Argument);
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            using var bytes = new MemoryStream();
            var output = process.StandardOutput.BaseStream.CopyToAsync(bytes, timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.WriteLineAsync(request);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            await output;
            return (process.ExitCode, bytes.ToArray(), await errors);
        }
        finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
    }
}
