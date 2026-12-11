using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using PhotoArchive.App.Localization;
using PhotoArchive.App.Review;
using SkiaSharp;

namespace PhotoArchive.IntegrationTests;

[Collection("Avalonia GUI")]
public sealed class VideoPlaybackTests
{
    [AvaloniaFact]
    public async Task Native_disposal_waits_for_a_concurrent_frame_copy_and_is_idempotent()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "Fixtures", "playback.mp4");
        using var renderer = new LibVlcFrameRenderer(source, 256, 144, enableAudio: false);
        var frameReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        renderer.FrameReady += (_, _) => frameReady.TrySetResult();
        Assert.True(renderer.Play());
        await frameReady.Task.WaitAsync(TimeSpan.FromSeconds(8));
        using var stop = new CancellationTokenSource();
        var copying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var copies = Task.Run(() =>
        {
            copying.TrySetResult();
            while (!stop.IsCancellationRequested)
            {
                try { renderer.CopyFrame(); }
                catch (ObjectDisposedException) { return; }
                Thread.Yield();
            }
        });
        try
        {
            await copying.Task.WaitAsync(TimeSpan.FromSeconds(5));
            renderer.Dispose();
            await copies.WaitAsync(TimeSpan.FromSeconds(5));
            renderer.Dispose();
            Assert.Throws<ObjectDisposedException>(() => renderer.CopyFrame());
        }
        finally { stop.Cancel(); }
    }

    [AvaloniaTheory]
    [InlineData("mp4")]
    [InlineData("avi")]
    public async Task Windows_decodes_video_with_audio_and_supports_pause_seek_end_and_replay(string extension)
    {
        var source = Path.Combine(AppContext.BaseDirectory, "Fixtures", $"playback.{extension}");
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-native-video-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var copy = Path.Combine(root, $"copied.{extension}");
        File.Copy(source, copy);
        LibVlcFrameRenderer? renderer = null;
        var player = new VideoPlayerControl(copy, CreatePoster(root), path => renderer = new LibVlcFrameRenderer(path, 319, 179));
        var window = new Window { Width = 720, Height = 520, Content = player };
        try
        {
            window.Show();
            var poster = player.FindControl<Image>("VideoImage")!.Source;
            Assert.NotNull(poster);
            Assert.Null(renderer);
            PressPlayback(player, window);
            await WaitForAsync(() => player.ViewModel.State == VideoPlaybackState.Playing, player);
            Assert.NotNull(renderer);
            await WaitForAsync(() => renderer.AudioTrackCount > 0 && player.ViewModel.CanSeek, player);
            Assert.True(renderer.AudioEnabled);
            var decoded = renderer.CopyFrame();
            Assert.Equal(renderer.Width * renderer.Height * 4, decoded.Length);
            var nativePlane = (IntPtr)typeof(LibVlcFrameRenderer).GetField("framePointer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(renderer)!;
            Assert.Equal(0, nativePlane.ToInt64() % 32);
            Assert.Equal(0, renderer.Pitch % 32);
            Assert.True(decoded.Where((_, index) => index % 4 != 3).Distinct().Count() > 16, "The decoder must deliver a real color-pattern frame.");
            Assert.InRange(player.ViewModel.DurationMilliseconds, 2500, 4000);
            Assert.NotSame(poster, player.FindControl<Image>("VideoImage")!.Source);
            var activeFrame = player.FindControl<Image>("VideoImage")!.Source;
            LanguageStore.Current.SetLanguage("sv");
            Assert.Equal("Spelar", player.FindControl<TextBlock>("StatusTextBlock")!.Text);
            Assert.Equal(VideoPlaybackState.Playing, player.ViewModel.State);
            Assert.Equal("Pausa", player.FindControl<Button>("PlaybackButton")!.Content);
            Assert.Same(activeFrame, player.FindControl<Image>("VideoImage")!.Source);
            LanguageStore.Current.SetLanguage("en");
            if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_GUI_CAPTURE_DIRECTORY") is { Length: > 0 } captureDirectory)
            {
                Directory.CreateDirectory(captureDirectory);
                using var capture = window.CaptureRenderedFrame();
                Assert.NotNull(capture);
                capture.Save(Path.Combine(captureDirectory, $"video-{extension}.png"));
            }
            PressPlayback(player, window);
            Assert.Equal(VideoPlaybackState.Paused, player.ViewModel.State);
            await WaitForAsync(() => !renderer.IsPlaying, player);
            player.FindControl<Slider>("SeekSlider")!.Value = 1200;
            Assert.False(player.ViewModel.HasError);
            PressPlayback(player, window);
            await WaitForAsync(() => player.ViewModel.State == VideoPlaybackState.Ended, player);
            Assert.Equal("Play again", player.FindControl<Button>("PlaybackButton")!.Content);
            PressPlayback(player, window);
            await WaitForAsync(() => player.ViewModel.State == VideoPlaybackState.Playing && player.ViewModel.CurrentMilliseconds < 1000, player);
            Assert.True(renderer.AudioEnabled);
        }
        finally
        {
            LanguageStore.Current.SetLanguage("en");
            window.Close();
            player.Dispose();
            Assert.Equal(VideoPlaybackState.Disposed, player.ViewModel.State);
            File.Move(copy, copy + ".released");
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task Native_corrupt_video_keeps_its_poster_and_can_retry_without_leaking_the_file()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-corrupt-video-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "broken.mp4");
        await File.WriteAllBytesAsync(source, [0, 0, 0, 24, 0x66, 0x74, 0x79, 0x70]);
        var player = new VideoPlayerControl(source, CreatePoster(root));
        var window = new Window { Width = 720, Height = 520, Content = player };
        try
        {
            window.Show();
            var poster = player.FindControl<Image>("VideoImage")!.Source;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                PressPlayback(player, window);
                await WaitForAsync(() => player.ViewModel.HasError, player, expectError: true);
                Assert.Same(poster, player.FindControl<Image>("VideoImage")!.Source);
                Assert.True(player.FindControl<TextBlock>("PlaybackErrorTextBlock")!.IsVisible);
                Assert.False(player.ViewModel.CanSeek);
            }
        }
        finally { window.Close(); player.Dispose(); File.Move(source, source + ".released"); Directory.Delete(root, true); }
    }

    [AvaloniaFact]
    public async Task Unavailable_codec_and_failed_seek_keep_the_poster_with_localized_retry_feedback()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-video-retry-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var attempts = 0;
        var playback = new ControlledSession();
        var player = new VideoPlayerControl("fixture.mp4", CreatePoster(root), _ =>
        {
            if (attempts++ == 0) throw new DllNotFoundException("Fixture missing decoder");
            return playback;
        });
        var window = new Window { Width = 720, Height = 520, Content = player };
        try
        {
            window.Show();
            var poster = player.FindControl<Image>("VideoImage")!.Source;
            PressPlayback(player, window);
            Assert.True(player.ViewModel.HasError);
            Assert.Same(poster, player.FindControl<Image>("VideoImage")!.Source);
            LanguageStore.Current.SetLanguage("sv");
            Assert.StartsWith("Videouppspelning", player.FindControl<TextBlock>("PlaybackErrorTextBlock")!.Text);
            PressPlayback(player, window);
            await WaitForAsync(() => player.ViewModel.State == VideoPlaybackState.Playing, player);
            Assert.False(player.ViewModel.HasError);
            Assert.NotSame(poster, player.FindControl<Image>("VideoImage")!.Source);
            player.FindControl<Slider>("SeekSlider")!.Value = 2000;
            Assert.Equal(VideoPlaybackState.Failed, player.ViewModel.State);
            Assert.Same(poster, player.FindControl<Image>("VideoImage")!.Source);
            Assert.StartsWith("Det gick inte", player.FindControl<TextBlock>("PlaybackErrorTextBlock")!.Text);
            Assert.Equal(1, playback.DisposeCalls);
        }
        finally { LanguageStore.Current.SetLanguage("en"); window.Close(); Directory.Delete(root, true); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Missing_or_corrupt_poster_is_a_clickable_placeholder(bool corrupt)
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-video-poster-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var poster = Path.Combine(root, "poster.jpg");
        if (corrupt) File.WriteAllBytes(poster, [1, 2, 3]);
        using var player = new VideoPlayerControl("missing.mp4", poster);
        var window = new Window { Width = 720, Height = 520, Content = player };
        try
        {
            window.Show();
            Assert.True(player.FindControl<TextBlock>("NoPosterText")!.IsVisible);
            PressPlayback(player, window);
            Assert.True(player.ViewModel.HasError);
            Assert.Contains("missing", player.ViewModel.ErrorMessage);
            Assert.True(player.FindControl<Button>("VideoSurfaceButton")!.IsEnabled);
        }
        finally { window.Close(); Directory.Delete(root, true); }
    }

    private static void PressPlayback(VideoPlayerControl player, Window window)
    {
        Assert.True(player.FindControl<Button>("PlaybackButton")!.Focus());
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
    }

    private static async Task WaitForAsync(Func<bool> ready, VideoPlayerControl player, bool expectError = false)
    {
        var until = DateTime.UtcNow.AddSeconds(12);
        while (!ready() && DateTime.UtcNow < until && (expectError || !player.ViewModel.HasError))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Assert.True(ready(), $"Video operation did not complete. State={player.ViewModel.State}; {player.ViewModel.ErrorMessage}");
    }

    private static string CreatePoster(string root)
    {
        var path = Path.Combine(root, "poster.jpg");
        using var bitmap = new SKBitmap(32, 24);
        bitmap.Erase(SKColors.DarkBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private sealed class ControlledSession : IVideoPlaybackSession
    {
        public event EventHandler? FrameReady;
        public event EventHandler? PlaybackEnded { add { } remove { } }
        public event EventHandler<VideoPlaybackPosition>? PositionChanged;
        public event EventHandler<VideoPlaybackFailure>? PlaybackFailed { add { } remove { } }
        public int Width => 2;
        public int Height => 2;
        public bool HasEnded => false;
        public int DisposeCalls { get; private set; }
        public bool Play() { PositionChanged?.Invoke(this, new(0, 5000)); FrameReady?.Invoke(this, EventArgs.Empty); return true; }
        public void Pause() { }
        public bool SeekToMilliseconds(long value) => false;
        public byte[] CopyFrame() => Enumerable.Repeat((byte)100, 16).ToArray();
        public void Dispose() => DisposeCalls++;
    }
}
