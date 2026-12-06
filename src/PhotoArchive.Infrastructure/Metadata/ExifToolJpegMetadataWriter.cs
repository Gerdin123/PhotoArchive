using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using PhotoArchive.Core.Preprocessing;

namespace PhotoArchive.Infrastructure.Metadata;

/// <summary>Edits a disposable JPEG staging copy. Publication and backup belong to ManagedMetadataWriteService.</summary>
public sealed class ExifToolJpegMetadataWriter(string executable = "exiftool") : IMetadataWriter
{
    public async Task WriteAsync(MetadataWriteRequest request, CancellationToken cancellationToken = default)
    {
        if (request.PreferSidecar || !new[] { ".jpg", ".jpeg" }.Contains(Path.GetExtension(request.FilePath), StringComparer.OrdinalIgnoreCase))
            throw new NotSupportedException("Embedded EXIF/XMP write-back supports JPEG copies only.");
        await using (var stream = File.OpenRead(request.FilePath))
        {
            var signature = new byte[3];
            if (await stream.ReadAsync(signature, cancellationToken) != 3 || !signature.AsSpan().SequenceEqual(new byte[] { 255, 216, 255 }))
                throw new InvalidDataException("The metadata target is not a JPEG image.");
        }

        var title = request.Title?.Trim() ?? string.Empty;
        var tags = (request.Tags ?? []).Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // JSON preserves Unicode and line breaks in user values; none become ExifTool command lines.
        var fields = new Dictionary<string, object> { ["SourceFile"] = Path.GetFullPath(request.FilePath),
            ["IFD0:ImageDescription"] = title, ["XMP-dc:Title"] = title, ["XMP-dc:Subject"] = tags };
        if (request.TakenDate is { } date)
        {
            var exifDate = date.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture);
            var offset = date.ToString("zzz", CultureInfo.InvariantCulture);
            fields["ExifIFD:DateTimeOriginal"] = exifDate;
            fields["ExifIFD:CreateDate"] = exifDate;
            fields["ExifIFD:OffsetTimeOriginal"] = offset;
            fields["ExifIFD:OffsetTimeDigitized"] = offset;
            fields["XMP-exif:DateTimeOriginal"] = date.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
            fields["XMP-xmp:CreateDate"] = date.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
        }
        var importPath = request.FilePath + ".metadata.json";
        try
        {
            await using (var import = new FileStream(importPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(import, new[] { fields }, cancellationToken: cancellationToken);
            await RunAsync(["-overwrite_original", "-P", "-charset", "filename=UTF8", "-EXIF:ImageDescription=", "-XMP-dc:Title=", "-XMP-dc:Subject=",
                "-json=" + Path.GetFullPath(importPath), Path.GetFullPath(request.FilePath)], cancellationToken);
        }
        finally { if (File.Exists(importPath)) File.Delete(importPath); }

        var json = await RunAsync(["-json", "-G1", "-charset", "filename=UTF8", "-EXIF:ImageDescription", "-XMP-dc:Title", "-XMP-dc:Subject",
            "-EXIF:DateTimeOriginal", "-EXIF:CreateDate", "-EXIF:OffsetTimeOriginal", "-EXIF:OffsetTimeDigitized",
            "-XMP-exif:DateTimeOriginal", "-XMP-xmp:CreateDate", Path.GetFullPath(request.FilePath)], cancellationToken);
        using var document = JsonDocument.Parse(json);
        var row = document.RootElement[0];
        string Read(string key) => row.TryGetProperty(key, out var value) ? value.GetString() ?? string.Empty : string.Empty;
        if (Read("IFD0:ImageDescription") != title || Read("XMP-dc:Title") != title)
            throw new InvalidDataException("Written JPEG title could not be verified.");
        var writtenTags = row.TryGetProperty("XMP-dc:Subject", out var subjects)
            ? subjects.ValueKind == JsonValueKind.Array ? subjects.EnumerateArray().Select(value => value.GetString()!).ToArray() : [subjects.GetString()!]
            : Array.Empty<string>();
        if (!tags.SequenceEqual(writtenTags, StringComparer.Ordinal))
            throw new InvalidDataException("Written JPEG tags could not be verified.");
        if (request.TakenDate is { } expectedDate)
        {
            var timestamp = expectedDate.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture);
            var offset = expectedDate.ToString("zzz", CultureInfo.InvariantCulture);
            if (Read("ExifIFD:DateTimeOriginal") != timestamp || Read("ExifIFD:CreateDate") != timestamp
                || Read("ExifIFD:OffsetTimeOriginal") != offset || Read("ExifIFD:OffsetTimeDigitized") != offset
                || Read("XMP-exif:DateTimeOriginal") != timestamp + offset || Read("XMP-xmp:CreateDate") != timestamp + offset)
                throw new InvalidDataException("Written JPEG dates could not be verified.");
        }
    }

    private async Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        if (arguments.Any(argument => argument.Contains('\n') || argument.Contains('\r')))
            throw new ArgumentException("ExifTool paths must not contain line breaks.");
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false),
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        // Windows Perl command-line decoding can lose non-ASCII characters. Feed paths through a UTF-8 argument stream.
        foreach (var argument in new[] { "-q", "-charset", "UTF8", "-@", "-" }) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Unable to start ExifTool.");
        var output = DrainAsync(process.StandardOutput, timeout.Token);
        var error = DrainAsync(process.StandardError, timeout.Token);
        try
        {
            foreach (var argument in arguments) await process.StandardInput.WriteLineAsync(argument.AsMemory(), timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(output, error);
            if (process.ExitCode != 0 || !string.IsNullOrWhiteSpace(error.Result))
                throw new InvalidOperationException("ExifTool could not safely write or verify the JPEG staging copy: " + error.Result.Trim());
            return output.Result;
        }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await process.WaitForExitAsync(cleanup.Token); await Task.WhenAll(output, error); }
            catch (Exception exception) when (exception is OperationCanceledException or IOException) { }
            cancellationToken.ThrowIfCancellationRequested();
            if (timeout.IsCancellationRequested) throw new TimeoutException("ExifTool metadata write timed out.");
            throw;
        }
    }

    private static async Task<string> DrainAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var buffer = new char[4096];
        var result = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (result.Length + count > 65536) throw new IOException("ExifTool returned too much diagnostic output.");
            result.Append(buffer, 0, count);
        }
        return result.ToString();
    }
}
