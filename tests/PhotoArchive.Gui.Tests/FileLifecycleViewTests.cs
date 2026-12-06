using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.IntegrationTests;

[Collection("Avalonia GUI")]
public sealed class FileLifecycleViewTests
{
    [AvaloniaTheory]
    [InlineData("mp4")]
    [InlineData("avi")]
    public async Task Active_video_is_released_before_delete_and_Edit_can_restore_the_deleted_copy(string extension)
    {
        using var fixture = await EditRedesignTests.EditFixture.CreateAsync();
        string original;
        string managed;
        await using (var context = PhotoArchiveDbContextFactory.Create(fixture.DatabasePath))
        {
            var file = await context.ArchiveFiles.SingleAsync(file => file.Id == fixture.PhotoId);
            original = Path.ChangeExtension(file.OriginalPath, extension);
            managed = Path.ChangeExtension(file.CurrentPath!, extension);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "playback." + extension), original);
            File.Copy(original, managed);
            file.ThumbnailPath = file.CurrentPath;
            context.Entry(file).Property(row => row.OriginalPath).CurrentValue = original;
            context.Entry(file).Property(row => row.Extension).CurrentValue = "." + extension;
            file.CurrentPath = managed; file.MediaKind = MediaKind.SupportedVideo;
            await context.SaveChangesAsync();
        }
        var originalHash = SHA256.HashData(await File.ReadAllBytesAsync(original));
        var (page, _) = await fixture.OpenAsync();
        var window = new Window { Width = 1280, Height = 1000, Content = page };
        try
        {
            window.Show();
            var player = Assert.IsType<VideoPlayerControl>(page.FindControl<ContentControl>("PreviewContent")!.Content);
            Click(player.FindControl<Button>("VideoSurfaceButton")!, window);
            await WaitForAsync(() => player.ViewModel.State == VideoPlaybackState.Playing);
            Click(FindButton(page, "Delete"), window);
            await WaitForAsync(() => fixture.Hidden);
            Assert.Equal(VideoPlaybackState.Disposed, player.ViewModel.State);
            Assert.False(File.Exists(managed));
            Assert.Equal(originalHash, SHA256.HashData(await File.ReadAllBytesAsync(original)));
            var (restorePage, restoreModel) = await fixture.OpenAsync(includeDeleted: true);
            window.Content = restorePage;
            window.UpdateLayout();
            Assert.True(restoreModel.IsDeleted);
            Assert.True(FindButton(restorePage, "Restore").IsVisible);
            Assert.False(FindButton(restorePage, "Delete").IsVisible);
            Click(FindButton(restorePage, "Restore"), window);
            await WaitForAsync(() => restoreModel.Feedback == "Restored.");
            Assert.True(File.Exists(managed));
            Assert.Equal(originalHash, SHA256.HashData(await File.ReadAllBytesAsync(managed)));
            Assert.Equal(originalHash, SHA256.HashData(await File.ReadAllBytesAsync(original)));
            await using var verification = PhotoArchiveDbContextFactory.Create(fixture.DatabasePath);
            Assert.Equal(ArchiveFileStatus.Processed, (await verification.ArchiveFiles.SingleAsync(file => file.Id == fixture.PhotoId)).Status);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Failed_image_delete_keeps_Edit_open_and_reopens_the_preview_after_releasing_its_reader()
    {
        using var fixture = await EditRedesignTests.EditFixture.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, "Deleted"), "blocked directory");
        var (page, model) = await fixture.OpenAsync();
        var window = new Window { Width = 1280, Height = 1000, Content = page };
        try
        {
            window.Show();
            var previous = Assert.IsType<PhotoInspectionControl>(page.FindControl<ContentControl>("PreviewContent")!.Content);
            // Delete while the image worker may still be opening; CloseAsync must await cancellation cleanup.
            Click(FindButton(page, "Delete"), window);
            await WaitForAsync(() => model.Feedback == "The managed copy could not be moved. No file was deleted.");
            Assert.False(fixture.Hidden);
            var resumed = Assert.IsType<PhotoInspectionControl>(page.FindControl<ContentControl>("PreviewContent")!.Content);
            Assert.NotSame(previous, resumed);
            await WaitForAsync(() => resumed.FindControl<Image>("RegionImage")!.Source is not null);
            Assert.True(File.Exists(model.Photo!.CurrentPath));
            Assert.Equal(await File.ReadAllBytesAsync(fixture.OriginalPath), await File.ReadAllBytesAsync(model.Photo.CurrentPath!));
        }
        finally { window.Close(); }
    }

    private static Button FindButton(Control control, string caption) => control.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, caption));
    private static void Click(Button button, Window window)
    {
        button.BringIntoView(); Dispatcher.UIThread.RunJobs(); Assert.True(button.Focus());
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
    }
    private static async Task WaitForAsync(Func<bool> ready)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (!ready() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
        Assert.True(ready());
    }
}
