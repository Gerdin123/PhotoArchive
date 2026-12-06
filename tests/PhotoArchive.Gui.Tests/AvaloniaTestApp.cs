using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using PhotoArchive.App;
using PhotoArchive.App.Localization;

[assembly: AvaloniaTestApplication(typeof(PhotoArchive.IntegrationTests.AvaloniaTestApp))]
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerAssembly)]

namespace PhotoArchive.IntegrationTests;

public static class AvaloniaTestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<PhotoArchiveApplication>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .AfterSetup(_ =>
        {
            System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            LanguageStore.Current.SetLanguage("en");
        });
}
