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
            using var process = StartExifTool(file.FullPath);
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

            var output = await stdout;
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
            {
                return fallbackEvidence;
            }

            return ParseEvidence(file.OriginalFileName, output, fallbackEvidence);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or JsonException or FormatException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return fallbackEvidence;
        }
    }

    private Process StartExifTool(string path)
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
        startInfo.ArgumentList.Add(path);

        return Process.Start(startInfo) ?? throw new InvalidOperationException("Unable to start ExifTool.");
    }

    private static DateInferenceEvidence ParseEvidence(
        string originalFileName,
        string json,
        DateInferenceEvidence fallbackEvidence)
    {
        using var document = JsonDocument.Parse(json);
        var first = document.RootElement.EnumerateArray().FirstOrDefault();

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
