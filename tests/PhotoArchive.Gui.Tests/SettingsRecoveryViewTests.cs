using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using PhotoArchive.App.Diagnostics;
using PhotoArchive.App.Localization;
using PhotoArchive.App.Review;

namespace PhotoArchive.IntegrationTests;

[Collection("Avalonia GUI")]
public sealed class SettingsRecoveryViewTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Recovery_notice_is_localized_dismissible_and_renewed_only_for_a_new_failure(bool validBackup)
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-settings-notice-{Guid.NewGuid():N}");
        var path = Path.Combine(root, "settings.json");
        var logs = Path.Combine(root, "logs");
        var store = new DirectorySetupSettingsStore(path, new FileApplicationLogger(logs));
        store.Save(new DirectorySetupSettings(null, null, null, ExternalPreprocessorTimeoutMinutes: 42));
        File.WriteAllText(path, "{partial");
        if (!validBackup) File.WriteAllText(path + ".bak", "invalid backup");
        var previousLanguage = LanguageStore.Current.Language;
        LanguageStore.Current.SetLanguage("en");
        var model = new ApplicationSettingsViewModel(store);
        var notice = new SettingsRecoveryNotice { DataContext = model };
        var window = new Window { Width = 720, Height = 220, Content = notice };
        try
        {
            window.Show();
            Assert.True(notice.FindControl<Border>("RecoveryBanner")!.IsVisible);
            Assert.Equal(validBackup ? 42m : 30m, model.ExternalTimeoutMinutes);
            Assert.Contains(validBackup ? "backup" : "Defaults", notice.FindControl<TextBlock>("RecoveryMessage")!.Text);
            var log = File.ReadAllText(Assert.Single(Directory.GetFiles(logs, "*.log")));
            Assert.Contains(validBackup ? "Settings recovery: Backup" : "Settings recovery: Defaults", log);
            Assert.Equal("{partial", File.ReadAllText(path));
            Assert.Empty(Directory.GetFiles(root, "*.db", SearchOption.AllDirectories));

            Assert.True(notice.FindControl<Button>("DismissButton")!.Focus());
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.False(notice.FindControl<Border>("RecoveryBanner")!.IsVisible);
            store.Load();
            Assert.False(notice.FindControl<Border>("RecoveryBanner")!.IsVisible);

            File.WriteAllText(path, "new incomplete file");
            store.Load();
            LanguageStore.Current.SetLanguage("sv");
            Assert.True(notice.FindControl<Border>("RecoveryBanner")!.IsVisible);
            Assert.StartsWith(validBackup ? "Inställningarna återställdes" : "Inställningarna kunde inte", notice.FindControl<TextBlock>("RecoveryMessage")!.Text);
            Assert.Contains(notice.GetLogicalDescendants().OfType<SelectableTextBlock>(), block =>
                block.Text?.StartsWith("Återställningslogg: ", StringComparison.Ordinal) == true && block.Text.Contains(logs, StringComparison.Ordinal));
        }
        finally { LanguageStore.Current.SetLanguage(previousLanguage); window.Close(); Directory.Delete(root, true); }
    }
}
