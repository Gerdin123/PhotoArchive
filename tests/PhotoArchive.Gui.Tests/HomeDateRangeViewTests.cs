using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using PhotoArchive.App.Localization;
using PhotoArchive.App.Review;

namespace PhotoArchive.IntegrationTests;

[Collection("Avalonia GUI")]
public sealed class HomeDateRangeViewTests
{
    [AvaloniaTheory]
    [InlineData(720)]
    [InlineData(1280)]
    public async Task Date_controls_apply_remove_and_validate_ranges_without_losing_other_filters(int width)
    {
        using var fixture = await EditRedesignTests.EditFixture.CreateAsync(localClock: true);
        var home = new HomePage(fixture.Repository, _ => { }, _ => { }, _ => Task.CompletedTask);
        await home.InitializeAsync();
        var model = Assert.IsType<HomePageViewModel>(home.DataContext);
        var window = new Window { Width = width, Height = 1100, Content = home };
        try
        {
            window.Show();
            home.FindControl<TextBox>("SearchTextBox")!.Text = "jpg";
            home.FindControl<TextBox>("FromDateTextBox")!.Text = "2020-01-02";
            home.FindControl<TextBox>("ThroughDateTextBox")!.Text = "2020-01-02";
            Click(home.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, "Apply")), window);
            await WaitForAsync(() => model.ActiveFilterItems.Count == 3);
            Assert.Equal(2, model.CurrentPhotos.Count);
            home.FindControl<TextBox>("ThroughDateTextBox")!.Text = "2020-01-01";
            Click(home.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, "Apply")), window);
            await WaitForAsync(() => model.HasDateRangeError);
            Assert.Equal(2, model.CurrentPhotos.Count);
            LanguageStore.Current.SetLanguage("sv");
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(home.GetLogicalDescendants().OfType<TextBlock>(), block => block.Text == "Startdatumet måste vara samma som eller före slutdatumet.");
            Assert.Equal("2020-01-02", model.FromDateText);
            LanguageStore.Current.SetLanguage("en");
            home.FindControl<TextBox>("ThroughDateTextBox")!.Text = "2020-01-02";
            await model.ApplyFiltersAsync();
            var chip = model.ActiveFilterItems.Single(item => item.Label.StartsWith("From date:", StringComparison.Ordinal));
            window.UpdateLayout();
            await WaitForAsync(() => home.GetLogicalDescendants().OfType<Button>().Any(button => ReferenceEquals(button.Command, chip.RemoveCommand)));
            Click(home.GetLogicalDescendants().OfType<Button>().Single(button => ReferenceEquals(button.Command, chip.RemoveCommand)), window);
            await WaitForAsync(() => model.ActiveFilterItems.Count == 2);
            Assert.Null(model.FromDateText);
            Assert.Equal("2020-01-02", model.ThroughDateText);
            Assert.Equal("jpg", model.SearchText);
            await home.RefreshAsync();
            Assert.Equal("2020-01-02", model.ThroughDateText);
        }
        finally { LanguageStore.Current.SetLanguage("en"); window.Close(); }
    }

    private static void Click(Button button, Window window)
    {
        button.BringIntoView(); Dispatcher.UIThread.RunJobs(); Assert.True(button.Focus());
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
    }
    private static async Task WaitForAsync(Func<bool> ready)
    {
        var until = DateTime.UtcNow.AddSeconds(12);
        while (!ready() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
        Assert.True(ready());
    }
}
