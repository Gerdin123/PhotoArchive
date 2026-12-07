using System.ComponentModel;
using System.Text.Json;

namespace PhotoArchive.App.Review;

// Pixel decoding only. Rust owns thumbnail encoding, publication, analysis, and manifest records.
internal static class ThumbnailDecodeWorker
{
    internal const string Argument = "--thumbnail-decode-worker";
    internal const int Protocol = 1;

    public static int Run()
    {
        try
        {
            Console.InputEncoding = new System.Text.UTF8Encoding(false, true);
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            RunAsync().GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
            or Win32Exception or ArgumentException or NotSupportedException or OperationCanceledException or JsonException)
        {
            Console.Error.WriteLine(error.GetType().Name + ": " + error.Message);
            return 1;
        }
    }

    private static async Task RunAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var path = JsonSerializer.Deserialize<string>(await Console.In.ReadLineAsync(timeout.Token) ?? "null");
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidDataException("The thumbnail decoder requires an absolute image path.");

        int width, height;
        ImageInspectionFrame frame;
        await using (var session = await ImageInspectionSession.OpenAsync(path, timeout.Token))
        {
            width = session.Width;
            height = session.Height;
            var scale = Math.Min(1, 480.0 / Math.Max(width, height));
            frame = await session.ReadAsync(new ImageInspectionRequest(new ImagePixelRegion(0, 0, width, height),
                Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale))), timeout.Token);
        }
        // Release source handles and the owned disk cache before reporting success.
        using var output = new BinaryWriter(Console.OpenStandardOutput());
        output.Write(Protocol);
        output.Write(width);
        output.Write(height);
        output.Write(frame.Request.OutputWidth);
        output.Write(frame.Request.OutputHeight);
        output.Write(frame.BgraPixels.Length);
        output.Write(frame.BgraPixels);
    }
}
