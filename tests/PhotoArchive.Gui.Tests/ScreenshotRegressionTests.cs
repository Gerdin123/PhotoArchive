using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Manifest;
using PhotoArchive.Infrastructure.Persistence;
using SkiaSharp;

namespace PhotoArchive.IntegrationTests;

[Collection("Avalonia GUI")]
public sealed class ScreenshotRegressionTests
{
    [AvaloniaTheory]
    [InlineData("en", false, false)]
    [InlineData("sv", false, false)]
    [InlineData("en", true, false)]
    [InlineData("sv", true, false)]
    [InlineData("en", false, true)]
    [InlineData("sv", false, true)]
    public async Task Updates_match_reviewed_screenshots(string language, bool confirmation, bool workActive)
    {
        var store = PhotoArchive.App.Localization.LanguageStore.Current;
        var previous = store.Language;
        store.SetLanguage(language);
        var activity = new ArchiveActivityCoordinator(new PhotoArchive.Infrastructure.InstalledOperationGate(null), new UpdatesWindowTests.QuietLogger());
        using var model = new UpdatesViewModel(new UpdatesWindowTests.ReadyService(), activity, [], new UpdatesWindowTests.QuietLogger());
        IDisposable? work = null;
        if (workActive) Assert.True(activity.TryBeginWork(out work));
        if (confirmation) model.RequestInstall();
        var window = new UpdatesWindow(model);
        try
        {
            window.Show();
            await Task.Delay(150);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            using var stream = new MemoryStream();
            frame.Save(stream);
            using var bitmap = SKBitmap.Decode(stream.ToArray());
            Assert.NotNull(bitmap);
            AssertScreenshot($"updates-{language}-" + (confirmation ? "confirm" : workActive ? "busy" : "ready"), bitmap);
        }
        finally { window.Close(); work?.Dispose(); store.SetLanguage(previous); }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("sv")]
    public async Task About_matches_reviewed_screenshot(string language)
    {
        var store = PhotoArchive.App.Localization.LanguageStore.Current;
        var previous = store.Language;
        store.SetLanguage(language);
        var window = new AboutWindow();
        try
        {
            window.Show();
            await Task.Delay(150);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            using var stream = new MemoryStream();
            frame.Save(stream);
            using var bitmap = SKBitmap.Decode(stream.ToArray());
            Assert.NotNull(bitmap);
            AssertScreenshot("about-" + language, bitmap);
        }
        finally { window.Close(); store.SetLanguage(previous); }
    }

    [AvaloniaTheory]
    [InlineData("setup-selection", 1280, 820)]
    [InlineData("setup-plan", 1280, 820)]
    [InlineData("setup-progress", 1280, 820)]
    [InlineData("setup-thumbnails", 1280, 820)]
    [InlineData("setup-summary", 1280, 820)]
    [InlineData("home-wide", 1280, 940)]
    [InlineData("home-narrow", 720, 820)]
    [InlineData("home-date-range", 1280, 1000)]
    [InlineData("home-date-error", 1280, 1000)]
    [InlineData("edit-wide", 1280, 820)]
    [InlineData("edit-narrow", 720, 820)]
    [InlineData("edit-confirmation", 1280, 1000)]
    [InlineData("edit-deleted", 1280, 1000)]
    [InlineData("edit-tags-wide", 1280, 1000)]
    [InlineData("edit-tags-narrow", 720, 1000)]
    [InlineData("edit-tags-merge", 1280, 1000)]
    [InlineData("video-poster", 720, 520)]
    [InlineData("video-playing", 720, 520)]
    public async Task Windows_views_match_reviewed_screenshots(string scenario, int width, int height)
    {
        using var fixture = new ScreenshotFixture();
        var view = await fixture.CreateViewAsync(scenario);
        var window = new Window { Width = width, Height = height, Content = view };
        try
        {
            window.Show();
            window.UpdateLayout();
            foreach (var viewer in window.GetVisualDescendants().OfType<ScrollViewer>()) viewer.AllowAutoHide = false;
            foreach (var scrollbar in window.GetVisualDescendants().OfType<ScrollBar>()) scrollbar.AllowAutoHide = false;
            if (scenario.StartsWith("edit-", StringComparison.Ordinal))
            {
                var inspection = Assert.IsType<PhotoInspectionControl>(((EditPage)view).FindControl<ContentControl>("PreviewContent")!.Content);
                await WaitForAsync(() => inspection.FindControl<Image>("RegionImage")!.Source is not null);
            }
            if (scenario == "video-playing")
            {
                var player = Assert.IsType<VideoPlayerControl>(view);
                player.ViewModel.TogglePlayback();
                await WaitForAsync(() => player.ViewModel.State == VideoPlaybackState.Playing);
            }
            await Task.Delay(250);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            using var rendered = window.CaptureRenderedFrame();
            Assert.NotNull(rendered);
            using var stream = new MemoryStream();
            rendered.Save(stream);
            using var actual = SKBitmap.Decode(stream.ToArray());
            Assert.NotNull(actual);
            AssertScreenshot(scenario, actual);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Setup_plan_buttons_resolve_approval_without_starting_a_copy(bool approve)
    {
        using var fixture = new ScreenshotFixture();
        var setup = Assert.IsType<SetupPage>(await fixture.CreateViewAsync("setup-plan"));
        var model = Assert.IsType<SetupPageViewModel>(setup.DataContext);
        var response = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        SetField(model, "pendingPlanApproval", response);
        var window = new Window { Width = 1280, Height = 820, Content = setup };
        try
        {
            window.Show();
            var caption = approve ? SetupPlanText.Approve : SetupPlanText.Decline;
            Click(setup.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, caption)), window);
            Assert.Equal(approve, await response.Task.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.False(model.IsPlanApprovalVisible);
            Assert.Empty(Directory.GetFiles(fixture.Root, "*.jpg", SearchOption.AllDirectories));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Setup_cancel_button_cancels_the_active_run_and_disables_itself()
    {
        using var fixture = new ScreenshotFixture();
        var setup = Assert.IsType<SetupPage>(await fixture.CreateViewAsync("setup-progress"));
        var model = Assert.IsType<SetupPageViewModel>(setup.DataContext);
        var window = new Window { Width = 1280, Height = 820, Content = setup };
        try
        {
            window.Show();
            var cancel = setup.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, SetupPlanText.Cancel));
            Assert.True(cancel.IsEnabled);
            Click(cancel, window);
            Assert.True(fixture.RunCancellation!.IsCancellationRequested);
            Assert.False(cancel.IsEnabled);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void Screenshot_comparison_detects_content_changes_while_tolerating_small_color_rounding()
    {
        using var expected = new SKBitmap(32, 32);
        expected.Erase(SKColors.White);
        using var actual = new SKBitmap(32, 32);
        actual.Erase(new SKColor(250, 250, 250));
        Assert.Equal(0, CountChangedPixels(expected, actual));
        using (var canvas = new SKCanvas(actual))
        using (var paint = new SKPaint { Color = SKColors.Black }) canvas.DrawRect(0, 0, 8, 8, paint);
        Assert.Equal(64, CountChangedPixels(expected, actual));
    }

    private static void AssertScreenshot(string name, SKBitmap actual)
    {
        var repository = FindRepositoryRoot();
        var baseline = Path.Combine(repository, "tests", "PhotoArchive.Gui.Tests", "Snapshots", name + ".png");
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_UPDATE_SCREENSHOTS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(baseline)!);
            Save(actual, baseline);
            return;
        }
        var artifact = Path.Combine(repository, "obj", "screenshot-failures", name + ".actual.png");
        if (!File.Exists(baseline))
        {
            Save(actual, artifact);
            Assert.Fail($"Screenshot baseline is missing: {baseline}. Actual render: {artifact}.");
        }
        using var expected = SKBitmap.Decode(baseline);
        Assert.NotNull(expected);
        if (expected.Width != actual.Width || expected.Height != actual.Height)
        {
            Save(actual, artifact);
            Assert.Fail($"Screenshot dimensions changed for {name}. Actual render: {artifact}.");
        }
        var changed = CountChangedPixels(expected, actual);
        // Ignore small antialiasing differences and a blinking caret, while detecting layout/content changes.
        if (changed > actual.Width * actual.Height * 0.0005)
        {
            Save(actual, artifact);
            Assert.Fail($"Screenshot changed for {name}: {changed} pixels. Baseline: {baseline}. Actual: {artifact}.");
        }
    }

    private static int CountChangedPixels(SKBitmap expected, SKBitmap actual)
    {
        var left = expected.Pixels;
        var right = actual.Pixels;
        return left.Zip(right).Count(pair => Math.Abs(pair.First.Red - pair.Second.Red) > 12
            || Math.Abs(pair.First.Green - pair.Second.Green) > 12 || Math.Abs(pair.First.Blue - pair.Second.Blue) > 12
            || Math.Abs(pair.First.Alpha - pair.Second.Alpha) > 12);
    }

    private static void Save(SKBitmap bitmap, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var output = File.Create(path);
        data.SaveTo(output);
    }

    private static async Task WaitForAsync(Func<bool> ready)
    {
        var until = DateTime.UtcNow.AddSeconds(12);
        while (!ready() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
        Assert.True(ready(), "The screenshot fixture did not settle.");
    }

    private static void Click(Button button, Window window)
    {
        button.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        Assert.True(button.Focus());
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
    }

    private static void Invoke(object model, string name, params object?[] arguments) =>
        model.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, arguments);
    private static void SetField(object model, string name, object value) =>
        model.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(model, value);

    private static string FindRepositoryRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PhotoArchive.slnx"))) root = root.Parent;
        return root?.FullName ?? throw new DirectoryNotFoundException("Repository root is missing.");
    }

    private sealed class ScreenshotFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), $"photoarchive-screenshot-{Guid.NewGuid():N}");
        public CancellationTokenSource? RunCancellation { get; private set; }
        private EditRedesignTests.EditFixture? archive;

        public async Task<Control> CreateViewAsync(string scenario)
        {
            Directory.CreateDirectory(Root);
            if (scenario.StartsWith("setup-", StringComparison.Ordinal))
            {
                var setup = CreateSetup(scenario);
                setup.FindControl<TextBlock>("SummaryLogDirectoryTextBlock")!.Text = @"Logs: X:\PhotoArchive\Logs";
                return setup;
            }
            if (scenario.StartsWith("video-", StringComparison.Ordinal)) return CreateVideo();
            archive = await EditRedesignTests.EditFixture.CreateAsync(localClock: true);
            if (scenario.StartsWith("edit-", StringComparison.Ordinal))
            {
                if (scenario.StartsWith("edit-tags", StringComparison.Ordinal))
                {
                    await archive.Repository.AddTagAsync(archive.PhotoId, "Family", TagType.Person);
                    await archive.Repository.AddTagAsync(archive.PhotoId, "Gathering", TagType.Event);
                }
                if (scenario == "edit-deleted") await archive.Repository.SoftDeleteAsync(archive.PhotoId);
                var (page, editModel) = await archive.OpenAsync(includeDeleted: scenario == "edit-deleted");
                if (scenario == "edit-confirmation")
                {
                    editModel.RequestEmbeddedWriteCommand.Execute(null);
                    page.FindControl<SelectableTextBlock>("EmbeddedWriteTargetPath")!.Text = @"X:\PhotoArchive\Cleaned\Photos\2020-2029\20200102 - 1.jpg";
                }
                if (scenario.StartsWith("edit-tags", StringComparison.Ordinal))
                {
                    await editModel.OpenTagManagerAsync();
                    editModel.TagManager.SelectedTag = editModel.TagManager.Tags.Single(tag => tag.Name == "Family");
                    if (scenario == "edit-tags-merge")
                    {
                        editModel.TagManager.MergeTarget = editModel.TagManager.Tags.Single(tag => tag.Name == "Gathering");
                        editModel.TagManager.RequestMergeCommand.Execute(null);
                    }
                }
                return page;
            }
            await archive.Repository.AddTagAsync(archive.PhotoId, "Family", TagType.Person);
            await using (var context = PhotoArchiveDbContextFactory.Create(archive.DatabasePath))
            {
                var neighbor = await context.ArchiveFiles.SingleAsync(file => file.Id != archive.PhotoId);
                neighbor.Status = ArchiveFileStatus.NeedsReview;
                (await context.PhotoMetadata.SingleAsync(metadata => metadata.ArchiveFileId == neighbor.Id)).DateConfidence = DateConfidence.Low;
                await context.SaveChangesAsync();
            }
            var appearance = new ApplicationSettingsViewModel(new DirectorySetupSettingsStore(Path.Combine(Root, "settings.json")));
            var home = new HomePage(archive.Repository, _ => { }, _ => { }, _ => Task.CompletedTask, appearance);
            await home.InitializeAsync();
            var model = Assert.IsType<HomePageViewModel>(home.DataContext);
            model.SearchText = "jpg";
            model.Year = "2020";
            model.ToggleAdvancedFiltersCommand.Execute(null);
            await model.ApplyFiltersAsync();
            Assert.Equal(2, model.PhotoItems.Count);
            if (scenario.StartsWith("home-date-", StringComparison.Ordinal))
            {
                model.FromDateText = "2020-01-02";
                model.ThroughDateText = "2020-01-02";
                await model.ApplyFiltersAsync();
                if (scenario == "home-date-error") { model.FromDateText = "2020-02-30"; await model.ApplyFiltersAsync(); }
            }
            home.FindControl<TextBlock>("ArchiveNameTextBlock")!.Text = "Cleaned";
            home.FindControl<TextBlock>("ArchiveRootTextBlock")!.Text = @"X:\PhotoArchive\Cleaned";
            home.FindControl<TextBlock>("DatabasePathTextBlock")!.Text = @"Database: X:\PhotoArchive\Cleaned\photoarchive.db";
            return home;
        }

        private SetupPage CreateSetup(string scenario)
        {
            var store = new DirectorySetupSettingsStore(Path.Combine(Root, "settings.json"));
            store.Save(new DirectorySetupSettings(@"X:\PhotoArchive\Original", @"X:\PhotoArchive\Cleaned", @"X:\PhotoArchive\Cleaned\photoarchive.db", PreprocessorEngine.CSharpInProcess));
            var setup = new SetupPage(@"X:\PhotoArchive\Cleaned\photoarchive.db", _ => Task.CompletedTask, _ => { }, store);
            var model = Assert.IsType<SetupPageViewModel>(setup.DataContext);
            setup.FindControl<TextBlock>("LogDirectoryTextBlock")!.Text = @"Logs: X:\PhotoArchive\Logs";
            setup.FindControl<TextBlock>("SummaryLogDirectoryTextBlock")!.Text = @"X:\PhotoArchive\Logs";
            if (scenario == "setup-selection") return setup;
            Invoke(model, "ShowProgressStage");
            RunCancellation = new CancellationTokenSource();
            SetField(model, "activeRun", RunCancellation);
            typeof(ObservableViewModel).GetMethod("OnPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, [nameof(model.CanCancelPreprocessing)]);
            if (scenario == "setup-plan")
            {
                model.GetType().GetProperty(nameof(model.IsProgressVisible))!.SetValue(model, false);
                var file = new ManifestFileRecord(@"X:\PhotoArchive\Original\fixture.jpg", @"X:\PhotoArchive\Cleaned\Photos\2020-2029\2020\20200102 - 1.jpg",
                    new string('1', 64), MediaKind.SupportedImage, new DateTimeOffset(2020, 1, 2, 3, 0, 0, TimeSpan.Zero), DateConfidence.High, "EXIF", false, null, null, "Planned", null);
                var manifest = new PreprocessingManifest("fixture", DateTimeOffset.UnixEpoch, @"X:\PhotoArchive\Original", @"X:\PhotoArchive\Cleaned", new(false, false), [file], 1);
                Invoke(model, "SetPlanPreview", new PreprocessingPreview(@"X:\PhotoArchive\Cleaned\Manifests\preview.json", manifest, false));
            }
            else if (scenario == "setup-summary")
            {
                Invoke(model, "ShowSummaryStage", new DirectorySetupResult(true, 10, 7, 1, 1, 1, 4 * 1024 * 1024, TimeSpan.FromSeconds(20),
                    @"X:\PhotoArchive\Cleaned\photoarchive.db", @"X:\PhotoArchive\Cleaned", "Directory preprocessed and opened with C# in-process preprocessor."));
            }
            else
            {
                var thumbnails = scenario == "setup-thumbnails";
                Invoke(model, "ReportProgress", new DirectorySetupProgress(thumbnails ? "Thumbnails" : "Analyzing",
                    thumbnails ? "Generated 3 of 10 thumbnail(s)." : "Analyzed 3 of 10: fixture-3.jpg", 10, 3, 10, 4 * 1024 * 1024, 30,
                    TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(28)));
            }
            return setup;
        }

        private VideoPlayerControl CreateVideo()
        {
            var poster = Path.Combine(Root, "poster.jpg");
            using var bitmap = new SKBitmap(64, 36);
            bitmap.Erase(new SKColor(70, 105, 145));
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
            File.WriteAllBytes(poster, data.ToArray());
            return new VideoPlayerControl("fixture.mp4", poster, _ => new SnapshotPlayback());
        }

        public void Dispose()
        {
            RunCancellation?.Dispose();
            archive?.Dispose();
            Directory.Delete(Root, true);
        }
    }

    private sealed class SnapshotPlayback : IVideoPlaybackSession
    {
        public event EventHandler? FrameReady;
        public event EventHandler? PlaybackEnded { add { } remove { } }
        public event EventHandler<VideoPlaybackPosition>? PositionChanged;
        public event EventHandler<VideoPlaybackFailure>? PlaybackFailed { add { } remove { } }
        public int Width => 16;
        public int Height => 9;
        public bool HasEnded => false;
        public bool Play() { PositionChanged?.Invoke(this, new(1000, 3000)); FrameReady?.Invoke(this, EventArgs.Empty); return true; }
        public void Pause() { }
        public bool SeekToMilliseconds(long value) => true;
        public byte[] CopyFrame()
        {
            var pixels = new byte[Width * Height * 4];
            for (var index = 0; index < pixels.Length; index += 4) { pixels[index] = 90; pixels[index + 1] = 135; pixels[index + 2] = 165; pixels[index + 3] = 255; }
            return pixels;
        }
        public void Dispose() { }
    }
}
