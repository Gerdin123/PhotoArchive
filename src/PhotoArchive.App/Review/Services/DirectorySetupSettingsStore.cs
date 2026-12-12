using System.Security.Cryptography;
using System.Text.Json;
using PhotoArchive.App.Diagnostics;

namespace PhotoArchive.App.Review;

public enum SettingsRecoveryKind { Backup, Defaults, BackupWriteFailed }
public sealed record SettingsRecovery(SettingsRecoveryKind Kind, string Message);

public sealed class DirectorySetupSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, MaxDepth = 16 };
    private static readonly object FileGate = new();
    private static readonly string[] Fields = ["InputRoot", "OutputRoot", "DatabasePath", "PreprocessorEngine", "ExternalPreprocessorTimeoutMinutes", "Language"];
    private readonly string settingsPath;
    private readonly IApplicationLogger logger;
    private string? lastRecoveryFingerprint;
    private bool noticeDismissed;

    public static DirectorySetupSettingsStore Default { get; } = new();

    public DirectorySetupSettingsStore(string? settingsPath = null, IApplicationLogger? logger = null)
    {
        this.settingsPath = Path.GetFullPath(settingsPath ?? GetDefaultSettingsPath());
        this.logger = logger ?? AppLog.Current;
    }

    public event EventHandler? RecoveryNoticeChanged;
    public SettingsRecovery? Recovery { get; private set; }
    public bool HasRecoveryNotice => Recovery is not null && !noticeDismissed;
    public string RecoveryNotice => HasRecoveryNotice ? Recovery!.Message : string.Empty;
    public string RecoveryLogDirectory => logger.IsPersistentLogAvailable ? logger.LogDirectory : string.Empty;
    private string BackupPath => settingsPath + ".bak";

    public void DismissRecoveryNotice()
    {
        noticeDismissed = true;
        RecoveryNoticeChanged?.Invoke(this, EventArgs.Empty);
    }

    public DirectorySetupSettings Load()
    {
        lock (FileGate) return LoadCore();
    }

    private DirectorySetupSettings LoadCore()
    {
        var primary = Read(settingsPath);
        if (primary.Settings is not null)
        {
            lastRecoveryFingerprint = null;
            return primary.Settings;
        }
        var backup = Read(BackupPath);
        if (primary.Missing && backup.Missing) return Defaults();
        var fingerprint = primary.Fingerprint + ":" + backup.Fingerprint;
        var details = $"Primary '{settingsPath}': {primary.Error ?? "missing"}. Backup '{BackupPath}': {backup.Error ?? (backup.Settings is not null ? "valid" : "missing")}.";
        if (backup.Settings is not null)
        {
            RecordRecovery(SettingsRecoveryKind.Backup, fingerprint,
                "Settings were recovered from the last valid backup.", details);
            return backup.Settings;
        }
        RecordRecovery(SettingsRecoveryKind.Defaults, fingerprint,
            "Settings could not be recovered. Defaults are being used.", details);
        return Defaults();
    }

    public void Save(DirectorySetupSettings settings)
    {
        lock (FileGate) SaveCore(settings);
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
        Validate(settings);
        var directory = Path.GetDirectoryName(settingsPath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = TemporaryPath(settingsPath);
        var content = JsonSerializer.SerializeToUtf8Bytes(new SettingsEnvelope(1, settings), JsonOptions);
        try
        {
            WriteDurably(temporaryPath, content);
            var previous = Read(settingsPath);
            if (previous.Settings is not null)
            {
                // Publish a durable valid backup first; a corrupt primary must never replace it.
                WriteBackup(JsonSerializer.SerializeToUtf8Bytes(new SettingsEnvelope(1, previous.Settings), JsonOptions));
            }
            if (previous.Missing) File.Move(temporaryPath, settingsPath);
            else File.Replace(temporaryPath, settingsPath, null, ignoreMetadataErrors: true);
            lastRecoveryFingerprint = null;
            logger.Info(nameof(DirectorySetupSettingsStore), $"Settings saved atomically to '{settingsPath}'.");
            if (Read(BackupPath).Settings is null)
            {
                try { WriteBackup(content); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    RecordRecovery(SettingsRecoveryKind.BackupWriteFailed, "backup-write:" + error.Message,
                        "Settings were saved, but their backup could not be updated.",
                        $"Backup '{BackupPath}' could not be updated: {error.Message}");
                }
            }
        }
        finally { CleanTemporaryFile(temporaryPath); }
    }

    private void WriteBackup(byte[] content)
    {
        var temporaryPath = TemporaryPath(BackupPath);
        try
        {
            WriteDurably(temporaryPath, content);
            if (File.Exists(BackupPath)) File.Replace(temporaryPath, BackupPath, null, ignoreMetadataErrors: true);
            else File.Move(temporaryPath, BackupPath);
            logger.Info(nameof(DirectorySetupSettingsStore), $"Valid settings backup written to '{BackupPath}'.");
        }
        finally { CleanTemporaryFile(temporaryPath); }
    }

    private static void WriteDurably(string path, byte[] content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        stream.Write(content);
        stream.Flush(flushToDisk: true);
    }

    private void CleanTemporaryFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.Warning(nameof(DirectorySetupSettingsStore), $"Could not remove settings temporary file '{path}': {error.Message}");
        }
    }

    private static string TemporaryPath(string target) =>
        Path.Combine(Path.GetDirectoryName(target)!, $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");

    private static SettingsReadResult Read(string path)
    {
        byte[]? content = null;
        try
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (stream.Length > 1024 * 1024) throw new InvalidDataException("Settings file exceeds the one-megabyte limit.");
                content = new byte[checked((int)stream.Length)];
                stream.ReadExactly(content);
                if (stream.ReadByte() != -1) throw new InvalidDataException("Settings file changed while being read.");
            }
            using var textStream = new MemoryStream(content, writable: false);
            using var reader = new StreamReader(textStream, new System.Text.UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
            using var document = JsonDocument.Parse(reader.ReadToEnd(), new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            RequireObject(root);
            var versioned = root.TryGetProperty("Version", out var version);
            var payload = root;
            if (versioned)
            {
                if (!version.TryGetInt32(out var number) || number != 1) throw new InvalidDataException("Unsupported settings document version.");
                if (!root.TryGetProperty("Settings", out payload)) throw new InvalidDataException("Settings payload is missing.");
                RequireObject(payload);
                foreach (var field in Fields)
                    if (!payload.TryGetProperty(field, out _)) throw new InvalidDataException($"Settings field '{field}' is missing.");
            }
            else if (!Fields.Any(field => root.TryGetProperty(field, out _)))
            {
                throw new InvalidDataException("The file contains no recognized settings.");
            }
            var settings = payload.Deserialize<DirectorySetupSettings>(JsonOptions) ?? throw new InvalidDataException("Settings payload is null.");
            if ((int?)settings.PreprocessorEngine == 1) settings = settings with { PreprocessorEngine = PhotoArchive.App.Review.PreprocessorEngine.CSharpInProcess };
            if ((int?)settings.PreprocessorEngine is 3 or 4) settings = settings with { PreprocessorEngine = PhotoArchive.App.Review.PreprocessorEngine.RustCli };
            if (!versioned)
            {
                // Earlier releases omitted optional preferences and normalized invalid timeout values.
                settings = settings with
                {
                    ExternalPreprocessorTimeoutMinutes = DirectorySetupSettings.IsValidExternalPreprocessorTimeout(settings.ExternalPreprocessorTimeoutMinutes)
                        ? settings.ExternalPreprocessorTimeoutMinutes : DirectorySetupSettings.DefaultExternalPreprocessorTimeoutMinutes,
                    PreprocessorEngine = settings.PreprocessorEngine is { } engine && !Enum.IsDefined(engine) ? null : settings.PreprocessorEngine,
                    Language = settings.Language is null or "en" or "sv" ? settings.Language : null
                };
            }
            Validate(settings);
            return new(settings, false, null, Fingerprint(content));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(null, true, null, "missing");
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return new(null, false, error.Message, content is null ? error.GetType().Name + ":" + error.Message : Fingerprint(content));
        }
    }

    private static void RequireObject(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Settings must be a JSON object.");
        if (value.EnumerateObject().GroupBy(property => property.Name, StringComparer.Ordinal).Any(group => group.Count() > 1))
            throw new InvalidDataException("Settings contain duplicate properties.");
    }

    private static void Validate(DirectorySetupSettings settings)
    {
        if (settings.PhotoCardSizePercent is < 100 or > 200 || settings.PhotoCardSizePercent % 25 != 0)
            throw new ArgumentOutOfRangeException(nameof(settings), "The photo card size is invalid.");
        if (!DirectorySetupSettings.IsValidExternalPreprocessorTimeout(settings.ExternalPreprocessorTimeoutMinutes))
            throw new ArgumentOutOfRangeException(nameof(settings), "The settings timeout is invalid.");
        if (settings.Language is not (null or "en" or "sv")) throw new ArgumentException("The settings language is invalid.", nameof(settings));
        if (settings.PreprocessorEngine is { } engine && !Enum.IsDefined(engine)) throw new ArgumentException("The settings engine is invalid.", nameof(settings));
        foreach (var path in new[] { settings.InputRoot, settings.OutputRoot, settings.DatabasePath })
            if (!string.IsNullOrWhiteSpace(path)) _ = Path.GetFullPath(path);
    }

    private void RecordRecovery(SettingsRecoveryKind kind, string fingerprint, string message, string details)
    {
        if (lastRecoveryFingerprint == fingerprint) return;
        lastRecoveryFingerprint = fingerprint;
        Recovery = new(kind, message);
        noticeDismissed = false;
        logger.Warning(nameof(DirectorySetupSettingsStore), $"Settings recovery: {kind}. {details}");
        RecoveryNoticeChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string Fingerprint(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static DirectorySetupSettings Defaults() => new(null, null, null);
    private sealed record SettingsEnvelope(int Version, DirectorySetupSettings Settings);
    private sealed record SettingsReadResult(DirectorySetupSettings? Settings, bool Missing, string? Error, string Fingerprint);

    public static string GetDefaultSettingsPath()
    {
        return Path.Combine(PhotoArchive.Infrastructure.ApplicationStoragePaths.GetUserDataRoot(), "settings.json");
    }
}
