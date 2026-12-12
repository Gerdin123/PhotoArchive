using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using PhotoArchive.Core.Preprocessing;
using PhotoArchive.Infrastructure.Metadata;

namespace PhotoArchive.Infrastructure;

public sealed class ExifToolMetadataReader : IMetadataReader
{
    private readonly IMetadataReader fallbackReader;
    private readonly string? executable;

    public ExifToolMetadataReader(IMetadataReader fallbackReader, string? executable = null)
    {
        this.fallbackReader = fallbackReader;
        this.executable = executable;
    }

    public async Task<DateInferenceEvidence> ReadDateEvidenceAsync(
        ScannedFile file,
        CancellationToken cancellationToken = default)
    {
        var fallbackEvidence = await fallbackReader.ReadDateEvidenceAsync(file, cancellationToken);

        try
        {
            var (code, json) = await RunAsync([file], cancellationToken);
            if (code != 0 || string.IsNullOrWhiteSpace(json)) return fallbackEvidence;
            using var document = JsonDocument.Parse(json);
            return ParseEvidence(file.OriginalFileName, document.RootElement.EnumerateArray().FirstOrDefault(), fallbackEvidence);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or JsonException or FormatException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return fallbackEvidence;
        }
    }

    internal async Task<DateInferenceEvidence[]> ReadGroupAsync(ScannedFile[] files, CancellationToken token)
    {
        var evidence = new DateInferenceEvidence[files.Length];
        for (var i = 0; i < files.Length; i++)
            evidence[i] = await fallbackReader.ReadDateEvidenceAsync(files[i], token);

        var matched = new bool[files.Length];
        try
        {
            var (code, json) = await RunAsync(files, token);
            using var document = JsonDocument.Parse(json);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var row in document.RootElement.EnumerateArray())
            {
                var source = TryReadString(row, "SourceFile");
                if (source is null || row.TryGetProperty("Error", out _) || (code != 0 && files.Length == 1)) continue;
                var index = Array.FindIndex(files, file => string.Equals(
                    file.FullPath, source.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar), comparison));
                if (index < 0) continue;
                evidence[index] = ParseEvidence(files[index].OriginalFileName, row, evidence[index]);
                matched[index] = true;
            }
        }
        catch (Win32Exception)
        {
            token.ThrowIfCancellationRequested();
            return evidence;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            token.ThrowIfCancellationRequested();
        }
        for (var i = 0; files.Length > 1 && i < files.Length; i++)
            if (!matched[i]) evidence[i] = await ReadDateEvidenceAsync(files[i], token);
        return evidence;
    }

    private async Task<(int ExitCode, string Json)> RunAsync(ScannedFile[] files, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = StartExifTool(files);
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // The process exited between the check and the kill.
            }

            throw;
        }

        return (process.ExitCode, await stdout);
    }

    private Process StartExifTool(ScannedFile[] files)
    {
        var startInfo = ExifToolProcess.CreateStartInfo(executable);

        startInfo.ArgumentList.Add("-json");
        startInfo.ArgumentList.Add("-DateTimeOriginal");
        startInfo.ArgumentList.Add("-CreateDate");
        startInfo.ArgumentList.Add("-DateCreated");
        startInfo.ArgumentList.Add("-Make");
        startInfo.ArgumentList.Add("-Model");
        startInfo.ArgumentList.Add("-ImageWidth");
        startInfo.ArgumentList.Add("-ImageHeight");
        foreach (var file in files) startInfo.ArgumentList.Add(file.FullPath);

        return Process.Start(startInfo) ?? throw new InvalidOperationException("Unable to start ExifTool.");
    }

    private static DateInferenceEvidence ParseEvidence(
        string originalFileName,
        JsonElement first,
        DateInferenceEvidence fallbackEvidence)
    {

        return new DateInferenceEvidence(
            OriginalFileName: originalFileName,
            ExifDateTimeOriginal: TryReadDate(first, "DateTimeOriginal"),
            ExifCreateDate: TryReadDate(first, "CreateDate"),
            XmpDateCreated: TryReadDate(first, "DateCreated"),
            FileCreatedDate: fallbackEvidence.FileCreatedDate,
            FileModifiedDate: fallbackEvidence.FileModifiedDate,
            CameraMake: TryReadString(first, "Make"),
            CameraModel: TryReadString(first, "Model"),
            Width: TryReadInt(first, "ImageWidth"),
            Height: TryReadInt(first, "ImageHeight"));
    }

    private static string? TryReadString(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(propertyName, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.String when !string.IsNullOrWhiteSpace(property.GetString()) => property.GetString(),
            JsonValueKind.Number => property.ToString(),
            _ => null
        };
    }

    private static int? TryReadInt(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(propertyName, out var property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var numeric))
        {
            return numeric;
        }

        if (property.ValueKind == JsonValueKind.String
            && int.TryParse(property.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static DateTimeOffset? TryReadDate(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(propertyName, out var property)
            || property.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = property.GetString();
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var formats = new[]
        {
            "yyyy:MM:dd HH:mm:ssK",
            "yyyy:MM:dd HH:mm:sszzz",
            "yyyy:MM:dd HH:mm:ss",
            "yyyy-MM-ddTHH:mm:ssK",
            "yyyy-MM-ddTHH:mm:sszzz",
            "yyyy-MM-ddTHH:mm:ss"
        };

        if (DateTimeOffset.TryParseExact(
            value,
            formats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,
            out var parsed))
        {
            return parsed;
        }

        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out parsed)
            ? parsed
            : null;
    }
}
