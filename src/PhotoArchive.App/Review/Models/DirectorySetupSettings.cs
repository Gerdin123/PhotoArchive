using System.Text.Json;

namespace PhotoArchive.App.Review;

public sealed record DirectorySetupSettings(
    string? InputRoot,
    string? OutputRoot,
    string? DatabasePath,
    PreprocessorEngine? PreprocessorEngine = null,
    int ExternalPreprocessorTimeoutMinutes = DirectorySetupSettings.DefaultExternalPreprocessorTimeoutMinutes,
    string? Language = null)
{
    public const int DefaultExternalPreprocessorTimeoutMinutes = 30;
    public const decimal MaximumExternalPreprocessorTimeoutMinutes = (uint.MaxValue - 1) / 60_000;

    public static bool IsValidExternalPreprocessorTimeout(decimal minutes) =>
        minutes is >= 1 and <= MaximumExternalPreprocessorTimeoutMinutes && minutes == decimal.Truncate(minutes);
}

public sealed class DirectorySetupSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly object FileGate = new();
    private readonly string settingsPath;

    public DirectorySetupSettingsStore(string? settingsPath = null)
    {
        this.settingsPath = settingsPath ?? GetDefaultSettingsPath();
    }

    public DirectorySetupSettings Load()
    {
        lock (FileGate)
        {
            return LoadCore();
        }
    }

    private DirectorySetupSettings LoadCore()
    {
        if (!File.Exists(settingsPath))
        {
            return new DirectorySetupSettings(null, null, null);
        }

        try
        {
            var settings = JsonSerializer.Deserialize<DirectorySetupSettings>(File.ReadAllText(settingsPath), JsonOptions)
                ?? new DirectorySetupSettings(null, null, null);
            return DirectorySetupSettings.IsValidExternalPreprocessorTimeout(settings.ExternalPreprocessorTimeoutMinutes)
                ? settings
                : settings with { ExternalPreprocessorTimeoutMinutes = DirectorySetupSettings.DefaultExternalPreprocessorTimeoutMinutes };
        }
        catch (JsonException)
        {
            return new DirectorySetupSettings(null, null, null);
        }
        catch (IOException)
        {
            return new DirectorySetupSettings(null, null, null);
        }
    }

    public void Save(DirectorySetupSettings settings)
    {
        lock (FileGate)
        {
            SaveCore(settings);
        }
    }

    public DirectorySetupSettings Update(Func<DirectorySetupSettings, DirectorySetupSettings> update)
    {
        lock (FileGate)
        {
            var settings = update(LoadCore());
            SaveCore(settings);
            return settings;
        }
    }

    private void SaveCore(DirectorySetupSettings settings)
    {
        var directory = Path.GetDirectoryName(settingsPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(settingsPath, JsonSerializer.Serialize(settings, JsonOptions));
    }

    public static string GetDefaultSettingsPath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var root = string.IsNullOrWhiteSpace(appData)
            ? Path.Combine(Path.GetTempPath(), "PhotoArchive")
            : Path.Combine(appData, "PhotoArchive");

        return Path.Combine(root, "settings.json");
    }
}
