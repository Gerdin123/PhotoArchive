using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using PhotoArchive.App.Review;

namespace PhotoArchive.IntegrationTests;

[Collection("Avalonia GUI")]
public sealed class HomeCardRecyclingTests
{
    [AvaloniaFact]
    public async Task Reused_card_controls_display_and_open_the_new_photo_and_reload_after_navigation()
    {
        using var fixture = await EditRedesignTests.EditFixture.CreateAsync();
        var opened = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var home = new HomePage(fixture.Repository, _ => { }, _ => { }, photo => { opened.TrySetResult(photo!.Id); return Task.CompletedTask; });
        await home.InitializeAsync();
        var model = Assert.IsType<HomePageViewModel>(home.DataContext);
        var window = new Window { Width = 1280, Height = 1000, Content = home };
        try
        {
            window.Show();
            window.UpdateLayout();
            var item = model.PhotoItems[0];
            var card = home.GetLogicalDescendants().OfType<PhotoThumbnailCard>().Single(control => ReferenceEquals(control.Photo, item.Photo));
            var firstId = item.Photo.Id;
            model.SelectedSortModeOption = model.SortOptions.Single(option => option.Mode == ReviewSortMode.DateDescending);
            await model.ApplyFiltersAsync();
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.Same(item, model.PhotoItems[0]);
            Assert.NotEqual(firstId, item.Photo.Id);
            Assert.Same(card, home.GetLogicalDescendants().OfType<PhotoThumbnailCard>().Single(control => control.Photo?.Id == item.Photo.Id));
            var button = home.GetLogicalDescendants().OfType<Button>().Single(control => ReferenceEquals(control.Command, item.OpenCommand));
            Assert.True(button.Focus());
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.Equal(item.Photo.Id, await opened.Task.WaitAsync(TimeSpan.FromSeconds(3)));
            window.Content = null;
            window.Content = home;
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, home.GetLogicalDescendants().OfType<PhotoThumbnailCard>().Count());
            Assert.Contains(home.GetLogicalDescendants().OfType<Image>(), image => image.Source is not null);
        }
        finally { window.Close(); }
    }
}
