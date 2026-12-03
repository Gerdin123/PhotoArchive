using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace PhotoArchive.App.Review;

public sealed partial class VideoPlayerControl : UserControl, IDisposable
{
    private readonly Bitmap? poster;
    private WriteableBitmap? videoBitmap;
    private bool updatingSeekSlider;
    private bool disposed;

    public VideoPlayerControl() : this(string.Empty) { }

    public VideoPlayerControl(string videoPath, string? thumbnailPath = null,
        Func<string, IVideoPlaybackSession>? createSession = null)
    {
        InitializeComponent();
        ViewModel = new VideoPlayerViewModel(videoPath, createSession);
        DataContext = ViewModel;
        poster = VideoPosterLoader.Load(thumbnailPath);
        ShowPoster(this, EventArgs.Empty);
        ViewModel.FrameAvailable += DisplayFrame;
        ViewModel.PosterRequested += ShowPoster;
        ViewModel.PropertyChanged += ViewModelPropertyChanged;
        SeekSlider.ValueChanged += SeekSliderValueChanged;
        DetachedFromVisualTree += (_, _) => Dispose();
    }

    public VideoPlayerViewModel ViewModel { get; }

    private void DisplayFrame(object? sender, VideoDisplayFrame frame)
    {
        if (disposed) return;
        if (frame.Width is <= 0 or > 4096 || frame.Height is <= 0 or > 4096
            || frame.Pixels.Length != checked(frame.Width * frame.Height * 4))
            throw new InvalidDataException("Invalid video frame dimensions or buffer length.");
        if (videoBitmap is null || videoBitmap.PixelSize != new PixelSize(frame.Width, frame.Height))
        {
            videoBitmap?.Dispose();
            videoBitmap = new WriteableBitmap(new PixelSize(frame.Width, frame.Height), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }
        using (var buffer = videoBitmap.Lock())
        {
            for (var row = 0; row < frame.Height; row++)
                Marshal.Copy(frame.Pixels, row * frame.Width * 4, buffer.Address + row * buffer.RowBytes, frame.Width * 4);
        }
        VideoImage.Source = videoBitmap;
        NoPosterText.IsVisible = false;
        VideoImage.InvalidateVisual();
    }

    private void ShowPoster(object? sender, EventArgs args)
    {
        if (disposed) return;
        VideoImage.Source = poster;
        NoPosterText.IsVisible = poster is null;
        videoBitmap?.Dispose();
        videoBitmap = null;
    }

    private void ViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (disposed || args.PropertyName is not (nameof(ViewModel.DurationMilliseconds) or nameof(ViewModel.CurrentMilliseconds))) return;
        updatingSeekSlider = true;
        try
        {
            SeekSlider.Maximum = Math.Max(1, ViewModel.DurationMilliseconds);
            SeekSlider.Value = Math.Clamp(ViewModel.CurrentMilliseconds, 0, SeekSlider.Maximum);
        }
        finally { updatingSeekSlider = false; }
    }

    private void SeekSliderValueChanged(object? sender, RangeBaseValueChangedEventArgs args)
    {
        if (!updatingSeekSlider && !disposed && ViewModel.CanSeek)
            ViewModel.SeekToMilliseconds((long)args.NewValue);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        ViewModel.FrameAvailable -= DisplayFrame;
        ViewModel.PosterRequested -= ShowPoster;
        ViewModel.PropertyChanged -= ViewModelPropertyChanged;
        ViewModel.Dispose();
        VideoImage.Source = null;
        videoBitmap?.Dispose();
        poster?.Dispose();
    }
}
