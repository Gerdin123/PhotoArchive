using Avalonia.Media.Imaging;

namespace PhotoArchive.App.Review;

internal static class VideoPosterLoader
{
    public static Bitmap? Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Bitmap.DecodeToWidth(stream, 640);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or InvalidOperationException or NullReferenceException)
        {
            // Avalonia 12's scaled bitmap decoder throws NullReferenceException for invalid bytes.
            // Keep this compatibility catch inside the decoder adapter, covered by the corrupt-poster test.
            return null;
        }
    }
}
