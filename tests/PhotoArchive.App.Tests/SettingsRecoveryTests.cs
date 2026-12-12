using System.Text.Json;
using System.Text.Json.Nodes;
using PhotoArchive.App.Diagnostics;
using PhotoArchive.App.Review;

namespace PhotoArchive.App.Tests;

public sealed class SettingsRecoveryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"photoarchive-settings-recovery-{Guid.NewGuid():N}");
    private readonly CapturingLogger logger = new();
    private string SettingsPath => Path.Combine(root, "settings.json");
    private string BackupPath => SettingsPath + ".bak";
    private DirectorySetupSettings Sample => new(Path.Combine(root, "original"), Path.Combine(root, "managed"),
        Path.Combine(root, "managed", "archive.db"), PreprocessorEngine.CSharpInProcess, 42, "sv");

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Retired_Rust_preferences_open_with_the_CSharp_engine(int previousValue)
    {
        var store = new DirectorySetupSettingsStore(SettingsPath, logger);
        store.Save(Sample);
        var document = JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        document["Settings"]!["PreprocessorEngine"] = previousValue;
        File.WriteAllText(SettingsPath, document.ToJsonString());
        var reopened = new DirectorySetupSettingsStore(SettingsPath, logger);
        Assert.Equal(Sample, reopened.Load());
        Assert.False(reopened.HasRecoveryNotice);
    }

    [Fact]
    public void First_launch_uses_defaults_without_a_recovery_notice()
    {
        var store = new DirectorySetupSettingsStore(SettingsPath, logger);
        Assert.Equal(new DirectorySetupSettings(null, null, null), store.Load());
        Assert.False(store.HasRecoveryNotice);
        Assert.Empty(logger.Warnings);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void First_save_and_rotations_keep_valid_backups_and_versioned_documents()
    {
        var store = new DirectorySetupSettingsStore(SettingsPath, logger);
        store.Save(Sample);
        Assert.Equal(Sample, store.Load());
        Assert.Equal(Sample, new DirectorySetupSettingsStore(BackupPath, logger).Load());
        using (var document = JsonDocument.Parse(File.ReadAllText(SettingsPath)))
        {
            Assert.Equal(1, document.RootElement.GetProperty("Version").GetInt32());
            Assert.Equal("sv", document.RootElement.GetProperty("Settings").GetProperty("Language").GetString());
        }
        var next = Sample with { ExternalPreprocessorTimeoutMinutes = 55, Language = "en" };
        store.Save(next);
        Assert.Equal(next, store.Load());
        Assert.Equal(Sample, new DirectorySetupSettingsStore(BackupPath, logger).Load());
        store.Save(next with { ExternalPreprocessorTimeoutMinutes = 65 });
        Assert.Equal(next, new DirectorySetupSettingsStore(BackupPath, logger).Load());
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        Assert.Contains(logger.Information, line => line.Contains("atomically", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("\"settings\"")]
    [InlineData("{\"unrecognized\":true}")]
    [InlineData("{\"InputRoot\":\"one\",\"InputRoot\":\"two\"}")]
    [InlineData("{\"Version\":2,\"Settings\":{}}")]
    [InlineData("{\"Version\":1}")]
    public void Invalid_primary_recovers_from_backup_without_overwriting_evidence(string invalid)
    {
        var store = new DirectorySetupSettingsStore(SettingsPath, logger);
        store.Save(Sample);
        File.WriteAllText(SettingsPath, invalid);
        Assert.Equal(Sample, store.Load());
        Assert.Equal(SettingsRecoveryKind.Backup, store.Recovery!.Kind);
        Assert.True(store.HasRecoveryNotice);
        Assert.Equal(invalid, File.ReadAllText(SettingsPath));
        Assert.Single(logger.Warnings);
        Assert.Contains("Primary", logger.Warnings[0]);
        Assert.Contains("Backup", logger.Warnings[0]);
        store.Load();
        Assert.Single(logger.Warnings);
        store.DismissRecoveryNotice();
        store.Load();
        Assert.False(store.HasRecoveryNotice);
        File.WriteAllText(SettingsPath, invalid + "different");
        store.Load();
        Assert.True(store.HasRecoveryNotice);
        Assert.Equal(2, logger.Warnings.Count);
    }

    [Theory]
    [InlineData("InputRoot")]
    [InlineData("OutputRoot")]
    [InlineData("DatabasePath")]
    [InlineData("PreprocessorEngine")]
    [InlineData("ExternalPreprocessorTimeoutMinutes")]
    [InlineData("Language")]
    public void Incomplete_versioned_payload_recovers_even_if_the_json_is_well_formed(string missingField)
    {
        var store = new DirectorySetupSettingsStore(SettingsPath, logger);
        store.Save(Sample);
        var document = JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        document["Settings"]!.AsObject().Remove(missingField);
        File.WriteAllText(SettingsPath, document.ToJsonString());
        Assert.Equal(Sample, store.Load());
        Assert.Equal(SettingsRecoveryKind.Backup, store.Recovery!.Kind);
        Assert.Contains(missingField, Assert.Single(logger.Warnings));
    }

    [Fact]
    public void Invalid_versioned_values_and_oversized_files_recover_safely()
    {
        var store = new DirectorySetupSettingsStore(SettingsPath, logger);
        store.Save(Sample);
        var valid = File.ReadAllText(SettingsPath);
        foreach (var (field, value) in new (string Field, JsonNode? Value)[]
                 { ("InputRoot", JsonValue.Create("bad\0path")), ("ExternalPreprocessorTimeoutMinutes", JsonValue.Create(-1)),
                     ("Language", JsonValue.Create("invalid")), ("PreprocessorEngine", JsonValue.Create(999)) })
        {
            var document = JsonNode.Parse(valid)!;
            document["Settings"]![field] = value;
            File.WriteAllText(SettingsPath, document.ToJsonString());
            Assert.Equal(Sample, store.Load());
            Assert.Equal(SettingsRecoveryKind.Backup, store.Recovery!.Kind);
        }
        File.WriteAllBytes(SettingsPath, new byte[1024 * 1024 + 1]);
        Assert.Equal(Sample, store.Load());
        Assert.Contains("one-megabyte", logger.Warnings.Last());
    }

    [Fact]
    public void Missing_primary_can_recover_and_no_valid_copy_uses_defaults()
    {
        var store = new DirectorySetupSettingsStore(SettingsPath, logger);
        store.Save(Sample);
        File.Delete(SettingsPath);
        Assert.Equal(Sample, store.Load());
        Assert.False(File.Exists(SettingsPath));
        File.WriteAllText(SettingsPath, "broken-primary");
        File.WriteAllText(BackupPath, "broken-backup");
        Assert.Equal(new DirectorySetupSettings(null, null, null), store.Load());
        Assert.Equal(SettingsRecoveryKind.Defaults, store.Recovery!.Kind);
        Assert.True(store.HasRecoveryNotice);
        Assert.Equal("broken-primary", File.ReadAllText(SettingsPath));
        Assert.Equal("broken-backup", File.ReadAllText(BackupPath));
    }

    [Fact]
    public void Save_after_recovery_does_not_promote_corrupt_primary_to_backup()
    {
        var store = new DirectorySetupSettingsStore(SettingsPath, logger);
        store.Save(Sample);
        File.WriteAllText(SettingsPath, "{partial");
        var recovered = store.Update(settings => settings with { Language = "en" });
        Assert.Equal(Sample with { Language = "en" }, recovered);
        Assert.Equal(recovered, store.Load());
        Assert.Equal(Sample, new DirectorySetupSettingsStore(BackupPath, logger).Load());
    }

    [Fact]
    public void Legacy_preferences_migrate_and_remain_valid_as_a_backup()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(SettingsPath, """{"InputRoot":"fixture-input","PreprocessorEngine":1}""");
        var store = new DirectorySetupSettingsStore(SettingsPath, logger);
        var legacy = store.Load();
        Assert.Equal("fixture-input", legacy.InputRoot);
        Assert.Equal(30, legacy.ExternalPreprocessorTimeoutMinutes);
        Assert.Equal(PreprocessorEngine.CSharpInProcess, legacy.PreprocessorEngine);
        Assert.False(store.HasRecoveryNotice);
        store.Update(settings => settings with { Language = "sv" });
        Assert.Equal(legacy, new DirectorySetupSettingsStore(BackupPath, logger).Load());
        Assert.Equal("sv", store.Load().Language);
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("utf16le")]
    [InlineData("utf16be")]
    public void Legacy_unicode_settings_with_a_byte_order_mark_are_not_mistaken_for_corruption(string encodingName)
    {
        Directory.CreateDirectory(root);
        var encoding = encodingName switch
        {
            "utf16le" => System.Text.Encoding.Unicode,
            "utf16be" => System.Text.Encoding.BigEndianUnicode,
            _ => new System.Text.UTF8Encoding(true)
        };
        File.WriteAllText(SettingsPath, """{"InputRoot":"bilder-åäö","Language":"sv"}""", encoding);
        var store = new DirectorySetupSettingsStore(SettingsPath, logger);
        Assert.Equal("bilder-åäö", store.Load().InputRoot);
        Assert.Equal("sv", store.Load().Language);
        Assert.False(store.HasRecoveryNotice);
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public void Interrupted_temporary_write_is_ignored_and_failed_publish_keeps_both_valid_copies()
    {
        var store = new DirectorySetupSettingsStore(SettingsPath, logger);
        store.Save(Sample);
        var primary = File.ReadAllBytes(SettingsPath);
        var backup = File.ReadAllBytes(BackupPath);
        var interrupted = Path.Combine(root, ".settings.json.interrupted.tmp");
        File.WriteAllText(interrupted, "{partial");
        Assert.Equal(Sample, store.Load());
        Assert.False(store.HasRecoveryNotice);
        using (File.Open(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var error = Record.Exception(() => store.Save(Sample with { Language = "en" }));
            Assert.True(error is IOException or UnauthorizedAccessException, $"Expected a denied publish, received {error?.GetType().Name ?? "no error"}.");
        }
        Assert.Equal(primary, File.ReadAllBytes(SettingsPath));
        Assert.Equal(backup, File.ReadAllBytes(BackupPath));
        Assert.Equal([interrupted], Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public void Backup_failure_is_visible_while_a_successfully_published_primary_stays_readable()
    {
        Directory.CreateDirectory(BackupPath);
        var store = new DirectorySetupSettingsStore(SettingsPath, logger);
        store.Save(Sample);
        Assert.Equal(Sample, store.Load());
        Assert.Equal(SettingsRecoveryKind.BackupWriteFailed, store.Recovery!.Kind);
        Assert.True(store.HasRecoveryNotice);
        Assert.Contains("backup could not be updated", store.RecoveryNotice);
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public async Task Concurrent_reader_observes_only_complete_documents_or_the_valid_backup()
    {
        var store = new DirectorySetupSettingsStore(SettingsPath, logger);
        store.Save(Sample);
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                foreach (var path in new[] { SettingsPath, BackupPath })
                {
                    try
                    {
                        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var document = JsonDocument.Parse(stream);
                        Assert.Equal(1, document.RootElement.GetProperty("Version").GetInt32());
                        var settings = document.RootElement.GetProperty("Settings");
                        Assert.Equal(JsonValueKind.Object, settings.ValueKind);
                        _ = settings.GetProperty("ExternalPreprocessorTimeoutMinutes").GetInt32();
                        _ = settings.GetProperty("Language").GetString();
                        Interlocked.Increment(ref reads);
                        started.TrySetResult();
                        break;
                    }
                    catch (IOException) { /* A replaced Windows filename can briefly be unavailable; the valid backup is durable first. */ }
                    catch (UnauthorizedAccessException) { }
                }
            }
        });
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (var index = 0; index < 12; index++) store.Save(Sample with { ExternalPreprocessorTimeoutMinutes = 30 + index });
        }
        finally { stop.Cancel(); await reader.WaitAsync(TimeSpan.FromSeconds(5)); }
        Assert.True(reads > 0);
        Assert.Equal(41, store.Load().ExternalPreprocessorTimeoutMinutes);
        Assert.Equal(40, new DirectorySetupSettingsStore(BackupPath, logger).Load().ExternalPreprocessorTimeoutMinutes);
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public void Unavailable_local_log_folder_falls_back_without_blocking_recovery()
    {
        Directory.CreateDirectory(root);
        var logPath = Path.Combine(root, "blocked-logs");
        File.WriteAllText(logPath, "This file prevents directory creation.");
        var fallback = Path.Combine(root, "fallback-logs");
        var fileLogger = new FileApplicationLogger(logPath, fallback);
        File.WriteAllText(SettingsPath, "{broken");
        var store = new DirectorySetupSettingsStore(SettingsPath, fileLogger);
        Assert.Equal(new DirectorySetupSettings(null, null, null), store.Load());
        Assert.Equal(fallback, fileLogger.LogDirectory);
        var log = File.ReadAllText(Assert.Single(Directory.GetFiles(fallback, "*.log")));
        Assert.Contains("Settings recovery: Defaults", log);
        Assert.Contains("LoggingFallback", log);
    }

    [Fact]
    public void Both_log_locations_unavailable_do_not_crash_settings_recovery()
    {
        Directory.CreateDirectory(root);
        var blocked = Path.Combine(root, "blocked-logs");
        File.WriteAllText(blocked, "blocked");
        File.WriteAllText(SettingsPath, "broken");
        var store = new DirectorySetupSettingsStore(SettingsPath, new FileApplicationLogger(blocked, blocked));
        Assert.Equal(new DirectorySetupSettings(null, null, null), store.Load());
        Assert.True(store.HasRecoveryNotice);
        Assert.Empty(store.RecoveryLogDirectory);
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private sealed class CapturingLogger : IApplicationLogger
    {
        public string LogDirectory => "fixture-logs";
        public List<string> Warnings { get; } = [];
        public List<string> Information { get; } = [];
        public void Info(string source, string message) => Information.Add(message);
        public void Warning(string source, string message) => Warnings.Add(message);
        public void Error(string source, string message, Exception? exception = null) => Warnings.Add(message);
    }
}
