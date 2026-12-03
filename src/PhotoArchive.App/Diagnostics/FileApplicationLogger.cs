using System.Globalization;

namespace PhotoArchive.App.Diagnostics;

public sealed class FileApplicationLogger : IApplicationLogger
{
    private static readonly object FileGate = new();
    private readonly string fallbackLogDirectory;
    private string currentLogDirectory;

    public FileApplicationLogger(string logDirectory, string? fallbackLogDirectory = null)
    {
        currentLogDirectory = logDirectory;
        this.fallbackLogDirectory = fallbackLogDirectory ?? Path.Combine(Path.GetTempPath(), "PhotoArchive", "Logs");
    }

    public string LogDirectory => currentLogDirectory;
    public bool IsPersistentLogAvailable { get; private set; } = true;

    public void Info(string source, string message)
    {
        Write("INF", source, message);
    }

    public void Warning(string source, string message)
    {
        Write("WRN", source, message);
    }

    public void Error(string source, string message, Exception? exception = null)
    {
        Write("ERR", source, exception is null ? message : $"{message} {exception}");
    }

    private void Write(string level, string source, string message)
    {
        var line = string.Join(
            " ",
            DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            level,
            Escape(source),
            Escape(message));

        lock (FileGate)
        {
            try
            {
                Append(currentLogDirectory, line);
                IsPersistentLogAvailable = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                try
                {
                    Append(fallbackLogDirectory, $"{line} LoggingFallback: {Escape(currentLogDirectory)}: {Escape(error.Message)}");
                    currentLogDirectory = fallbackLogDirectory;
                    IsPersistentLogAvailable = true;
                }
                catch (Exception fallbackError) when (fallbackError is IOException or UnauthorizedAccessException)
                {
                    // Logging must not crash startup or prevent settings recovery when storage is unavailable.
                    System.Diagnostics.Trace.WriteLine($"{line} LoggingFailure: {fallbackError.Message}");
                    IsPersistentLogAvailable = false;
                }
            }
        }
    }

    private static void Append(string directory, string line)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"photoarchive-{DateTime.UtcNow:yyyyMMdd}.log");
        File.AppendAllText(path, line + Environment.NewLine);
    }

    private static string Escape(string value)
    {
        return value
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
    }
}
