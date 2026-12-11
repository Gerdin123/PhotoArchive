using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Localization;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Persistence;
using SkiaSharp;

namespace PhotoArchive.IntegrationTests;

[Collection("Avalonia GUI")]
public sealed class EditRedesignTests
{
    [AvaloniaFact]
    public async Task Embedded_JPEG_write_needs_confirmation_and_cancel_leaves_files_untouched()
    {
        using var fixture = await EditFixture.CreateAsync();
        var (page, model) = await fixture.OpenAsync();
        var window = new Window { Width = 1280, Height = 920, Content = page };
        var before = await File.ReadAllBytesAsync(model.Photo!.CurrentPath!);
        try
        {
            window.Show();
            Assert.True(model.CanWriteEmbeddedMetadata);
            model.ConfirmEmbeddedWriteCommand.Execute(null); // Cannot bypass the request stage.
            Assert.False(model.IsEmbeddedWriteConfirmationVisible);
            model.IsMetadataExportExpanded = true;
            model.DateText = "Unsaved date";
            Click(FindButton(page, "Embed EXIF/XMP in JPEG..."));
            Assert.True(model.IsEmbeddedWriteConfirmationVisible);
            Assert.Equal(before, await File.ReadAllBytesAsync(model.Photo.CurrentPath!));
            Click(FindButton(page, "Cancel"));
            Assert.Equal("Unsaved date", model.DateText);
            Assert.False(model.IsEmbeddedWriteConfirmationVisible);
            await using (var context = PhotoArchiveDbContextFactory.Create(fixture.DatabasePath))
                Assert.Empty(await context.OperationLogs.Where(log => log.OperationType == "EmbeddedMetadataWrite").ToListAsync());
            Click(FindButton(page, "Embed EXIF/XMP in JPEG..."));
            Click(FindButton(page, "Confirm embedded write"));
            await WaitForAsync(() => model.Feedback == "EXIF and XMP written to the managed JPEG. A verified backup was retained.");
            Assert.False(model.IsEmbeddedWriteConfirmationVisible);
            Assert.Equal(before, await File.ReadAllBytesAsync(fixture.OriginalPath));
            Assert.NotEqual(before, await File.ReadAllBytesAsync(model.Photo.CurrentPath!));
            Assert.True(model.CanWriteEmbeddedMetadata);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(720)]
    [InlineData(960)]
    [InlineData(1280)]
    [InlineData(1600)]
    public async Task Layout_and_panel_restore_preserve_preview_and_unsaved_fields(int width)
    {
        using var fixture = await EditFixture.CreateAsync();
        var (page, model) = await fixture.OpenAsync();
        var window = new Window { Width = width, Height = 820, Content = page };
        try
        {
            window.Show();
            await WaitForAsync(() => page.Bounds.Width > 0);
            window.UpdateLayout();
            var preview = page.FindControl<ContentControl>("PreviewContent")!.Content;
            Assert.Equal(model.DateText, model.DisplayTakenDate);
            var metadata = page.FindControl<ReviewPanel>("MetadataPanel")!;
            var related = page.FindControl<ReviewPanel>("RelatedPanel")!;
            var editorGrid = page.FindControl<Grid>("EditorPanels")!;
            var rootGrid = page.FindControl<Grid>("EditGrid")!;
            var scroll = page.FindControl<ScrollViewer>("EditScrollViewer")!;
            Assert.Equal(720 <= width && width < 900 ? 1 : 3, rootGrid.ColumnDefinitions.Count);
            Assert.Equal(width >= 1180 ? 2 : 1, editorGrid.ColumnDefinitions.Count);
            Assert.True(metadata.Bounds.Width > 250);
            Assert.True(related.Bounds.Width > 250);
            Assert.True(page.FindControl<TextBox>("TitleTextBox")!.Bounds.Width > 100);
            if (width < 900) Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Assert.Contains(page.GetLogicalDescendants().OfType<TextBlock>(), block => block.Text == "Metadata and Tags");
            Assert.Contains(page.GetLogicalDescendants().OfType<TextBlock>(), block => block.Text == "Nearby and Related Images");
            var inspection = Assert.IsType<PhotoInspectionControl>(preview);
            await WaitForAsync(() => inspection.FindControl<Image>("RegionImage")!.Source is not null);
            if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_GUI_CAPTURE_DIRECTORY") is { Length: > 0 } captureDirectory)
            {
                Directory.CreateDirectory(captureDirectory);
                using var capture = window.CaptureRenderedFrame();
                Assert.NotNull(capture);
                capture.Save(Path.Combine(captureDirectory, $"edit-{width}.png"));
            }

            model.TitleText = "Unsaved title";
            model.DateText = "2021-02-03 04:05";
            model.TagNameText = "Unsubmitted tag";
            model.SelectedTagType = TagType.Place;
            Click(metadata.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, "Collapse")));
            window.UpdateLayout();
            Assert.False(metadata.IsVisible);
            Assert.True(page.FindControl<Button>("ShowMetadataButton")!.IsVisible);
            Assert.True(related.IsVisible);
            Click(related.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, "Collapse")));
            window.UpdateLayout();
            Assert.False(related.IsVisible);
            Assert.False(page.FindControl<GridSplitter>("LayoutSplitter")!.IsVisible);
            Click(page.FindControl<Button>("ShowMetadataButton")!);
            Click(page.FindControl<Button>("ShowRelatedButton")!);
            window.UpdateLayout();
            Assert.True(metadata.IsVisible);
            Assert.True(related.IsVisible);
            Assert.Equal("Unsaved title", model.TitleText);
            Assert.Equal("2021-02-03 04:05", model.DateText);
            Assert.Equal("Unsubmitted tag", model.TagNameText);
            Assert.Equal(TagType.Place, model.SelectedTagType);
            Assert.Same(preview, page.FindControl<ContentControl>("PreviewContent")!.Content);

            // Language changes and resize must also retain the active media surface.
            LanguageStore.Current.SetLanguage("sv");
            window.Width = width == 720 ? 1280 : 720;
            window.UpdateLayout();
            Assert.Same(preview, page.FindControl<ContentControl>("PreviewContent")!.Content);
            Assert.Equal("Unsaved title", model.TitleText);
            Assert.Equal("Metadata och taggar", metadata.Title);
            LanguageStore.Current.SetLanguage("en");
        }
        finally { LanguageStore.Current.SetLanguage("en"); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Rendered_Edit_commands_keep_metadata_tags_duplicates_and_soft_delete_working()
    {
        using var fixture = await EditFixture.CreateAsync();
        var (page, model) = await fixture.OpenAsync();
        var window = new Window { Width = 1280, Height = 820, Content = page };
        try
        {
            window.Show();
            await WaitForAsync(() => page.Bounds.Width > 0);
            var preview = page.FindControl<ContentControl>("PreviewContent")!.Content;
            var originalHash = SHA256.HashData(await File.ReadAllBytesAsync(fixture.OriginalPath));
            Assert.NotEmpty(model.NearbyPhotos);
            Assert.NotEmpty(model.RelatedPhotos);
            page.FindControl<TextBox>("TitleTextBox")!.Text = "Lake morning";
            Click(FindButton(page, "Save Title"));
            await WaitForAsync(() => model.Feedback == "Title saved.");
            Assert.Equal("Lake morning", (await fixture.Repository.GetDetailsAsync(fixture.PhotoId))!.Photo.Title);
            Assert.Same(preview, page.FindControl<ContentControl>("PreviewContent")!.Content);

            page.FindControl<TextBox>("DateTextBox")!.Text = "not-a-date";
            Click(FindButton(page, "Save Date"));
            Assert.Equal("Invalid date.", model.Feedback);
            Assert.True(model.HasFeedback);
            page.FindControl<TextBox>("DateTextBox")!.Text = "2021-02-03 04:05";
            Click(FindButton(page, "Save Date"));
            await WaitForAsync(() => model.Feedback == "Date saved in the archive.");
            Assert.Equal(2021, model.Photo!.InferredTakenDate!.Value.Year);
            Assert.Equal(2021, (await fixture.Repository.GetDetailsAsync(fixture.PhotoId))!.Photo.InferredTakenDate!.Value.Year);

            page.FindControl<TextBox>("TagNameTextBox")!.Text = "Vacation";
            page.FindControl<ComboBox>("TagTypeComboBox")!.SelectedItem = TagType.Event;
            Click(FindButton(page, "Add Tag"));
            await WaitForAsync(() => model.Feedback == "Tag added.");
            Assert.Equal("Vacation", Assert.Single(model.CurrentTags).Name);
            Assert.Equal(TagType.Event, Assert.Single(model.CurrentTags).Tag.Type);
            Assert.Equal(string.Empty, model.TagNameText);

            // Existing explicit write action is exercised only against the managed fixture copy.
            model.IsMetadataExportExpanded = true;
            page.FindControl<TextBox>("DateTextBox")!.Text = "2024-01-02 03:04";
            Assert.Contains("2021", model.SavedDateForExport);
            Click(FindButton(page, "Write XMP sidecar"));
            await WaitForAsync(() => model.Feedback == "Saved metadata written to an XMP sidecar.");
            Assert.Equal(originalHash, SHA256.HashData(await File.ReadAllBytesAsync(fixture.OriginalPath)));
            var remove = page.GetLogicalDescendants().OfType<Button>().Single(button => button.DataContext is TagRowItem);
            Click(remove);
            await WaitForAsync(() => model.Feedback == "Tag removed.");
            Assert.Empty(model.CurrentTags);

            page.FindControl<ComboBox>("CanonicalComboBox")!.SelectedItem = model.CanonicalOptions.Single(photo => photo.Id != fixture.PhotoId);
            Click(FindButton(page, "Mark as duplicate"));
            await WaitForAsync(() => model.Feedback == "Duplicate marked.");
            Assert.Equal(ArchiveFileStatus.Duplicate, model.Photo!.Status);
            Assert.NotEmpty(model.DuplicateGroup);
            Click(FindButton(page, "Delete"));
            await WaitForAsync(() => fixture.Hidden);
            await using var context = PhotoArchiveDbContextFactory.Create(fixture.DatabasePath);
            Assert.Equal(ArchiveFileStatus.Deleted, (await context.ArchiveFiles.SingleAsync(file => file.Id == fixture.PhotoId)).Status);
            Assert.NotEmpty(await context.ManualCorrections.ToListAsync());
            Assert.Contains(await context.OperationLogs.ToListAsync(), entry => entry.OperationType == "SoftDelete");
            Assert.Equal(originalHash, SHA256.HashData(await File.ReadAllBytesAsync(fixture.OriginalPath)));
        }
        finally { window.Close(); }
    }

    private static Button FindButton(Control control, string caption) =>
        control.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, caption));

    [AvaloniaTheory]
    [InlineData(".mp4", 720)]
    [InlineData(".mp4", 1280)]
    [InlineData(".avi", 720)]
    [InlineData(".avi", 1280)]
    public async Task Video_surface_is_retained_when_panels_or_layout_change(string extension, int width)
    {
        using var fixture = await EditFixture.CreateAsync();
        await using (var context = PhotoArchiveDbContextFactory.Create(fixture.DatabasePath))
        {
            var file = await context.ArchiveFiles.SingleAsync(file => file.Id == fixture.PhotoId);
            var videoPath = Path.ChangeExtension(file.CurrentPath!, extension);
            await File.WriteAllBytesAsync(videoPath, [1, 2, 3, 4]);
            var posterPath = file.CurrentPath;
            file.CurrentPath = videoPath;
            context.Entry(file).Property(nameof(ArchiveFile.Extension)).CurrentValue = extension;
            file.MediaKind = MediaKind.SupportedVideo;
            file.ThumbnailPath = posterPath;
            await context.SaveChangesAsync();
        }
        var (page, model) = await fixture.OpenAsync();
        var window = new Window { Width = width, Height = 820, Content = page };
        try
        {
            window.Show();
            await WaitForAsync(() => page.Bounds.Width > 0);
            var player = Assert.IsType<VideoPlayerControl>(page.FindControl<ContentControl>("PreviewContent")!.Content);
            model.ToggleMetadataCommand.Execute(null);
            model.ToggleRelatedCommand.Execute(null);
            window.Width = width == 720 ? 1280 : 720;
            window.UpdateLayout();
            Assert.Same(player, page.FindControl<ContentControl>("PreviewContent")!.Content);
            Assert.NotEmpty(player.GetLogicalDescendants().OfType<Slider>());
            Assert.NotEmpty(player.GetLogicalDescendants().OfType<Image>());
            model.ToggleMetadataCommand.Execute(null);
            model.ToggleRelatedCommand.Execute(null);
            Assert.True(page.FindControl<ReviewPanel>("MetadataPanel")!.IsVisible);
            Assert.True(page.FindControl<ReviewPanel>("RelatedPanel")!.IsVisible);
        }
        finally { window.Close(); }
    }
    private static void Click(Button button)
    {
        button.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        Assert.True(button.Focus());
        var window = Assert.IsType<Window>(TopLevel.GetTopLevel(button));
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Space, Avalonia.Input.RawInputModifiers.None);
        window.KeyReleaseQwerty(Avalonia.Input.PhysicalKey.Space, Avalonia.Input.RawInputModifiers.None);
    }

    private static async Task WaitForAsync(Func<bool> ready)
    {
        var timeout = DateTime.UtcNow.AddSeconds(15);
        while (!ready() && DateTime.UtcNow < timeout)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Assert.True(ready(), "The UI operation did not complete.");
    }

    internal sealed class EditFixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"photoarchive-edit-design-{Guid.NewGuid():N}");
        public Guid PhotoId { get; } = Guid.NewGuid();
        public string DatabasePath => Path.Combine(root, "managed", "archive.db");
        public string OriginalPath => Path.Combine(root, "original", "fixture.jpg");
        public PhotoReviewRepository Repository => new(DatabasePath);
        public bool Hidden { get; private set; }

        public static async Task<EditFixture> CreateAsync(bool localClock = false)
        {
            var fixture = new EditFixture();
            Directory.CreateDirectory(Path.GetDirectoryName(fixture.OriginalPath)!);
            var managed = Path.Combine(fixture.root, "managed", "Photos", "2020-2029", "2020", "20200102 - 1.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(managed)!);
            using (var bitmap = new SKBitmap(640, 480))
            {
                using var canvas = new SKCanvas(bitmap);
                canvas.Clear(new SKColor(82, 130, 157));
                using var paint = new SKPaint { Color = new SKColor(151, 181, 136) };
                canvas.DrawRect(0, 280, 640, 200, paint);
                using var image = SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
                await File.WriteAllBytesAsync(fixture.OriginalPath, data.ToArray());
            }
            File.Copy(fixture.OriginalPath, managed);
            await using var context = PhotoArchiveDbContextFactory.Create(fixture.DatabasePath);
            await context.Database.MigrateAsync();
            var neighborId = Guid.NewGuid();
            context.ArchiveFiles.AddRange(new[] { fixture.PhotoId, neighborId }.Select(id => new ArchiveFile
            {
                Id = id, OriginalPath = id == fixture.PhotoId ? fixture.OriginalPath : Path.Combine(fixture.root, "original", "neighbor.jpg"), CurrentPath = id == fixture.PhotoId ? managed : null,
                OriginalFileName = id == fixture.PhotoId ? "fixture.jpg" : "neighbor.jpg", Extension = ".jpg",
                MediaKind = MediaKind.SupportedImage, Status = ArchiveFileStatus.Processed,
                Sha256Hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(fixture.OriginalPath)))
            }));
            context.PhotoMetadata.AddRange(new[] { fixture.PhotoId, neighborId }.Select(id => new PhotoMetadata
            {
                ArchiveFileId = id, InferredTakenDate = new DateTimeOffset(2020, 1, 2, id == fixture.PhotoId ? 3 : 4, 0, 0,
                    localClock ? TimeZoneInfo.Local.GetUtcOffset(new DateTime(2020, 1, 2)) : TimeSpan.Zero),
                DateConfidence = DateConfidence.High, CameraMake = "Fixture", CameraModel = "Camera", Width = 640, Height = 480
            }));
            await context.SaveChangesAsync();
            return fixture;
        }

        public async Task<(EditPage Page, EditPageViewModel Model)> OpenAsync(bool includeDeleted = false)
        {
            var photos = (await Repository.GetPhotoPageAsync(new ReviewFilter(IncludeDeleted: includeDeleted), 1, 10)).Photos;
            var page = new EditPage(Repository, photos.Single(photo => photo.Id == PhotoId), photos, _ => { }, () => { Hidden = true; return Task.CompletedTask; });
            await page.InitializeAsync();
            return (page, Assert.IsType<EditPageViewModel>(page.DataContext));
        }

        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root, true);
        }
    }
}
