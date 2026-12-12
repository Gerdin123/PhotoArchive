using System.Globalization;
using System.Text.RegularExpressions;
using PhotoArchive.App.Localization;
using PhotoArchive.App.Review;

namespace PhotoArchive.App.Tests;

public sealed class LocalizationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"photoarchive-language-{Guid.NewGuid():N}");

    [Fact]
    public void Unresolved_display_bindings_render_empty_instead_of_framework_diagnostics()
    {
        foreach (var value in new object?[] { null, Avalonia.AvaloniaProperty.UnsetValue,
            Avalonia.Data.BindingOperations.DoNothing, new Avalonia.Data.BindingNotification(new InvalidOperationException("fixture"), Avalonia.Data.BindingErrorType.Error) })
            Assert.Equal(string.Empty, TranslationConverter.Instance.Convert(["en", value], typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("fixture", TranslationConverter.Instance.Convert(["en", "fixture"], typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(null, "sv-SE", "sv")]
    [InlineData(null, "sv-FI", "sv")]
    [InlineData(null, "en-GB", "en")]
    [InlineData(null, "de-DE", "en")]
    [InlineData("en", "sv-SE", "en")]
    [InlineData("sv", "en-US", "sv")]
    [InlineData("invalid", "sv-SE", "sv")]
    [InlineData("invalid", "fr-FR", "en")]
    public void Saved_preference_or_supported_system_language_is_used(string? preference, string system, string expected) =>
        Assert.Equal(expected, LanguageStore.ResolveLanguage(preference, CultureInfo.GetCultureInfo(system)));

    [Fact]
    public void Catalog_preserves_format_arguments_and_has_no_empty_translations()
    {
        var store = new LanguageStore();
        store.SetLanguage("sv");
        Assert.True(LanguageStore.SwedishCatalog.Count > 200);
        foreach (var (source, translation) in LanguageStore.SwedishCatalog)
        {
            Assert.False(string.IsNullOrWhiteSpace(translation));
            var sourceTokens = Regex.Matches(source, @"\{\d+\}").Select(match => match.Value).Order().ToArray();
            var translatedTokens = Regex.Matches(translation, @"\{\d+\}").Select(match => match.Value).Order().ToArray();
            Assert.Equal(sourceTokens, translatedTokens);
            // Exercise every template with arguments that must be preserved verbatim.
            var arguments = Enumerable.Range(0, 10).Select(index => (object)$"fixture{index}").ToArray();
            Assert.Equal(string.Format(CultureInfo.InvariantCulture, translation, arguments),
                store.Translate(string.Format(CultureInfo.InvariantCulture, source, arguments)));
        }
    }

    [Theory]
    [InlineData("Home", "Startsida")]
    [InlineData("Page 3 of 12", "Sida 3 av 12")]
    [InlineData("Status: NeedsReview", "Status: Behöver granskas")]
    [InlineData("Processed | High", "Bearbetad | Hög")]
    [InlineData("Home (Place)", "Home (Plats)")]
    [InlineData("Home (Place) (Custom)", "Home (Place) (Egen)")]
    [InlineData("Title: Home", "Titel: Home")]
    [InlineData("Camera: Unknown", "Kamera: Unknown")]
    [InlineData("Database: X:\\fixtures\\Home\\archive.db", "Databas: X:\\fixtures\\Home\\archive.db")]
    [InlineData("Search: Status: NeedsReview", "Sök: Status: NeedsReview")]
    [InlineData("2 visible on this page - 7 matching files - sorted by date ascending", "2 visas på denna sida – 7 matchande filer – sorterat efter datum stigande")]
    [InlineData("Unknown date - Processed", "Okänt datum – Bearbetad")]
    [InlineData("External diagnostic not in the catalog", "External diagnostic not in the catalog")]
    public void Only_owned_labels_and_explicit_enum_arguments_are_translated(string source, string expected)
    {
        var store = new LanguageStore();
        Assert.Equal(source, store.Translate(source));
        store.SetLanguage("sv");
        Assert.Equal(expected, store.Translate(source));
        store.SetLanguage("en");
        Assert.Equal(source, store.Translate(source));
    }

    [Fact]
    public void Language_notifications_are_emitted_once_and_invalid_values_do_not_change_state()
    {
        var store = new LanguageStore();
        var changes = new List<string?>();
        store.PropertyChanged += (_, change) => changes.Add(change.PropertyName);
        store.SetLanguage("sv");
        store.SetLanguage("sv");
        Assert.Throws<ArgumentOutOfRangeException>(() => store.SetLanguage("fr"));
        Assert.Equal("sv", store.Language);
        Assert.Equal([nameof(LanguageStore.Language)], changes);
    }

    [Fact]
    public void Both_pickers_follow_live_language_and_save_without_losing_other_preferences()
    {
        Directory.CreateDirectory(root);
        var settings = new DirectorySetupSettingsStore(Path.Combine(root, "settings.json"));
        settings.Save(new DirectorySetupSettings("input", "output", "archive.db", PreprocessorEngine.CSharpInProcess, 42));
        var language = new LanguageStore();
        var setup = new LanguageSettingsViewModel(settings, language);
        var menu = new LanguageSettingsViewModel(settings, language);
        var notified = false;
        menu.PropertyChanged += (_, change) => notified |= change.PropertyName == nameof(menu.Selected);

        setup.Selected = setup.Options.Single(option => option.Code == "sv");

        Assert.True(notified);
        Assert.Equal("sv", menu.Selected!.Code);
        var saved = settings.Load();
        Assert.Equal("sv", saved.Language);
        Assert.Equal("input", saved.InputRoot);
        Assert.Equal("output", saved.OutputRoot);
        Assert.Equal("archive.db", saved.DatabasePath);
        Assert.Equal(42, saved.ExternalPreprocessorTimeoutMinutes);
        Assert.Equal(PreprocessorEngine.CSharpInProcess, saved.PreprocessorEngine);
        // A later timeout change must also retain the selected language.
        settings.Update(previous => previous with { ExternalPreprocessorTimeoutMinutes = 35 });
        var restarted = new LanguageStore();
        restarted.SetLanguage(LanguageStore.ResolveLanguage(settings.Load().Language, CultureInfo.GetCultureInfo("de-DE")));
        Assert.Equal("sv", restarted.Language);
        menu.Selected = menu.Options[0];
        Assert.Equal("en", setup.Selected!.Code);
        Assert.Equal("en", settings.Load().Language);
    }

    [Fact]
    public void Failed_save_keeps_active_language_and_reports_failure()
    {
        Directory.CreateDirectory(root);
        // A directory cannot be replaced with a settings file.
        var store = new DirectorySetupSettingsStore(root);
        var language = new LanguageStore();
        var viewModel = new LanguageSettingsViewModel(store, language);
        viewModel.Selected = viewModel.Options[1];
        Assert.Equal("en", language.Language);
        Assert.Equal("en", viewModel.Selected!.Code);
        Assert.Contains("could not be saved", viewModel.Feedback);
        viewModel.Selected = null;
        viewModel.Selected = new LanguageOption("fr", "French");
        Assert.Equal("en", language.Language);
    }

    [Fact]
    public void Views_have_no_unlocalized_prose_and_every_literal_key_is_in_the_catalog()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PhotoArchive.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var appRoot = Path.Combine(directory.FullName, "src", "PhotoArchive.App");
        string[] neutral = ["PhotoArchive", "00:00", "1:1", "x", "yyyy-MM-dd HH:mm"];
        foreach (var path in Directory.EnumerateFiles(appRoot, "*.axaml", SearchOption.AllDirectories)
                     .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
        {
            var xaml = File.ReadAllText(path);
            foreach (Match attribute in Regex.Matches(xaml, "\\b(?:Text|Content|PlaceholderText|ToolTip.Tip|Title)=\"([^\"]*)\""))
            {
                var value = attribute.Groups[1].Value;
                Assert.True(value.Length == 0 || value.StartsWith('{') || neutral.Contains(value), $"Unlocalized text in {Path.GetFileName(path)}: {value}");
            }
            foreach (Match key in Regex.Matches(xaml, "\\{loc:Loc Text='([^']*)'\\}"))
            {
                Assert.Contains(System.Net.WebUtility.HtmlDecode(key.Groups[1].Value), LanguageStore.SwedishCatalog.Keys);
            }
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
