using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LibVLCSharp.Shared;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Input;

namespace PhotoArchive.App.Review;

public sealed partial class VideoPlayerControl : UserControl, IDisposable, INotifyPropertyChanged
{
    private readonly string videoPath;
    private readonly string? thumbnailPath;
    private LibVlcFrameRenderer? renderer;
    private WriteableBitmap? videoBitmap;
    private Bitmap? posterBitmap;
    private bool updatingSeekSlider;
    private bool disposed;
    private bool isPlayerVisible;
    private bool isFallbackVisible;
    private string statusText = string.Empty;
    private string durationText = "00:00 / --:--";
    private string fallbackMessage = string.Empty;

    public VideoPlayerControl()
        : this(string.Empty, null)
    {
    }

    public VideoPlayerControl(string videoPath, string? thumbnailPath = null)
    {
        InitializeComponent();
        this.videoPath = videoPath;
        this.thumbnailPath = thumbnailPath;
        TogglePlaybackCommand = new RelayCommand(_ => TogglePlayback());
        DataContext = this;
        StatusTextBlock.Text = StatusText;
        DurationTextBlock.Text = DurationText;
        FallbackMessageTextBlock.Text = FallbackMessage;
        SeekSlider.ValueChanged += SeekSliderValueChanged;
        DetachedFromVisualTree += (_, _) => Dispose();
        InitializePlayer();
    }

    public new event PropertyChangedEventHandler? PropertyChanged;

    public ICommand TogglePlaybackCommand { get; }

    public bool IsPlayerVisible
    {
        get => isPlayerVisible;
        private set => SetProperty(ref isPlayerVisible, value);
    }

    public bool IsFallbackVisible
    {
        get => isFallbackVisible;
        private set => SetProperty(ref isFallbackVisible, value);
    }

    public string StatusText
    {
        get => statusText;
        private set
        {
            if (SetProperty(ref statusText, value) && StatusTextBlock is not null)
            {
                StatusTextBlock.Text = value;
            }
        }
    }

    public string DurationText
    {
        get => durationText;
        private set
        {
            if (SetProperty(ref durationText, value) && DurationTextBlock is not null)
            {
                DurationTextBlock.Text = value;
            }
        }
    }

    public string FallbackMessage
    {
        get => fallbackMessage;
        private set
        {
            if (SetProperty(ref fallbackMessage, value) && FallbackMessageTextBlock is not null)
            {
                FallbackMessageTextBlock.Text = value;
            }
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        renderer?.Dispose();
        videoBitmap?.Dispose();
        posterBitmap?.Dispose();
    }

    private void InitializePlayer()
    {
        if (!File.Exists(videoPath))
        {
            ShowFallback("Video file is missing.");
            return;
        }

        try
        {
            renderer = new LibVlcFrameRenderer(videoPath, width: 640, height: 360);
            renderer.FrameReady += (_, _) => UpdateFrame();
            renderer.PlaybackEnded += (_, _) => UpdateEndedState();
            renderer.PositionChanged += (_, position) => UpdatePosition(position);
            videoBitmap = new WriteableBitmap(
                new PixelSize(renderer.Width, renderer.Height),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Premul);
            posterBitmap = LoadPosterBitmap(thumbnailPath);
            VideoImage.Source = posterBitmap ?? videoBitmap;
            StatusText = Path.GetFileName(videoPath);
            IsPlayerVisible = true;
            IsFallbackVisible = false;
        }
        catch (Exception exception) when (exception is VLCException
            or DllNotFoundException
            or InvalidOperationException
            or NotSupportedException)
        {
            ShowFallback("Video playback is unavailable in this environment.");
        }
    }

    private void ShowFallback(string message)
    {
        FallbackMessage = message;
        IsPlayerVisible = false;
        IsFallbackVisible = true;
    }

    private void TogglePlayback()
    {
        if (renderer is null)
        {
            return;
        }

        if (renderer.IsPlaying)
        {
            renderer.Pause();
            StatusText = "Paused";
            return;
        }

        if (renderer.Play())
        {
            StatusText = "Playing";
        }
    }

    private void UpdateEndedState()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!disposed)
            {
                StatusText = "Ended - click video to replay";
            }
        });
    }

    private void SeekSliderValueChanged(object? sender, RangeBaseValueChangedEventArgs args)
    {
        if (updatingSeekSlider || renderer is null || !SeekSlider.IsEnabled)
        {
            return;
        }

        renderer.SeekToMilliseconds((long)args.NewValue);
    }

    private void UpdateFrame()
    {
        if (disposed || renderer is null || videoBitmap is null)
        {
            return;
        }

        var frame = renderer.CopyFrame();
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (disposed || videoBitmap is null)
            {
                return;
            }

            using var frameBuffer = videoBitmap.Lock();
            Marshal.Copy(
                frame,
                0,
                frameBuffer.Address,
                Math.Min(frame.Length, frameBuffer.RowBytes * renderer.Height));
            VideoImage.Source = videoBitmap;
            VideoImage.InvalidateVisual();
        });
    }

    private void UpdatePosition(VideoPlaybackPosition position)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (disposed)
            {
                return;
            }

            updatingSeekSlider = true;
            SeekSlider.Maximum = Math.Max(1, position.DurationMilliseconds);
            SeekSlider.Value = Math.Clamp(
                position.CurrentMilliseconds,
                SeekSlider.Minimum,
                SeekSlider.Maximum);
            SeekSlider.IsEnabled = position.DurationMilliseconds > 0;
            updatingSeekSlider = false;
            DurationText = $"{FormatTime(position.CurrentMilliseconds)} / {FormatDuration(position.DurationMilliseconds)}";
        });
    }

    private static string FormatDuration(long milliseconds)
    {
        return milliseconds <= 0 ? "--:--" : FormatTime(milliseconds);
    }

    private static string FormatTime(long milliseconds)
    {
        var time = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes:00}:{time.Seconds:00}";
    }

    private static Bitmap? LoadPosterBitmap(string? thumbnailPath)
    {
        if (string.IsNullOrWhiteSpace(thumbnailPath) || !File.Exists(thumbnailPath))
        {
            return null;
        }

        try
        {
            using var stream = File.Open(thumbnailPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return new Bitmap(stream);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or NullReferenceException
            or ArgumentException
            or InvalidOperationException)
        {
            return null;
        }
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

}
