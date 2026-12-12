using PhotoArchive.App.Review;

namespace PhotoArchive.App.Tests;

public sealed class ApplicationSettingsViewModelTests : IDisposable
{
    private readonly string settingsPath = Path.Combine(Path.GetTempPath(), $"photoarchive-timeout-{Guid.NewGuid():N}.json");

    [Fact]
    public void Legacy_settings_default_to_thirty_minutes_and_keep_existing_preferences()
    {
        File.WriteAllText(settingsPath, """{"InputRoot":"fixture-input","PreprocessorEngine":1}""");
        var store = new DirectorySetupSettingsStore(settingsPath);
        var viewModel = new ApplicationSettingsViewModel(store);
        Assert.Equal(30m, viewModel.ExternalTimeoutMinutes);

        viewModel.ExternalTimeoutMinutes = 42m;
        viewModel.SaveExternalTimeoutCommand.Execute(null);

        var saved = store.Load();
        Assert.Equal(42, saved.ExternalPreprocessorTimeoutMinutes);
        Assert.Equal("fixture-input", saved.InputRoot);
        Assert.Equal(PreprocessorEngine.CSharpInProcess, saved.PreprocessorEngine);
        Assert.Equal(ApplicationSettingsText.TimeoutSaved, viewModel.Feedback);
        Assert.Equal(42m, new ApplicationSettingsViewModel(store).ExternalTimeoutMinutes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0d)]
    [InlineData(-1d)]
    [InlineData(1.5)]
    [InlineData(999999d)]
    public void Invalid_timeouts_do_not_replace_the_saved_value(double? minutes)
    {
        var store = new DirectorySetupSettingsStore(settingsPath);
        store.Save(new DirectorySetupSettings(null, null, null, ExternalPreprocessorTimeoutMinutes: 45));
        var viewModel = new ApplicationSettingsViewModel(store) { ExternalTimeoutMinutes = (decimal?)minutes };

        viewModel.SaveExternalTimeoutCommand.Execute(null);

        Assert.Equal(45, store.Load().ExternalPreprocessorTimeoutMinutes);
        Assert.Equal(ApplicationSettingsText.InvalidExternalTimeout, viewModel.Feedback);
    }

    [Fact]
    public void Out_of_range_persisted_timeout_falls_back_without_losing_paths()
    {
        File.WriteAllText(settingsPath, """{"DatabasePath":"archive.db","ExternalPreprocessorTimeoutMinutes":999999}""");
        var settings = new DirectorySetupSettingsStore(settingsPath).Load();

        Assert.Equal("archive.db", settings.DatabasePath);
        Assert.Equal(30, settings.ExternalPreprocessorTimeoutMinutes);
    }

    public void Dispose()
    {
        File.Delete(settingsPath);
        File.Delete(settingsPath + ".bak");
    }
}
