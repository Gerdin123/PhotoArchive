using LibVLCSharp.Shared;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace PhotoArchive.App.Review;

public sealed class LibVlcFrameRenderer : IDisposable
{
    private static readonly TimeSpan FirstFrameTimeout = TimeSpan.FromSeconds(8);
    private readonly object frameLock = new();
    private readonly LibVLC libVlc;
    private readonly Media media;
    private readonly MediaPlayer mediaPlayer;
    private readonly MediaPlayer.LibVLCVideoLockCb lockCallback;
    private readonly MediaPlayer.LibVLCVideoUnlockCb unlockCallback;
    private readonly MediaPlayer.LibVLCVideoDisplayCb displayCallback;
    private readonly byte[] frameBuffer;
    private readonly GCHandle frameBufferHandle;
    private readonly TaskCompletionSource firstFrame =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool hasStarted;
    private bool hasEnded;
    private bool disposed;

    public LibVlcFrameRenderer(string videoPath, uint width = 480, uint height = 270, bool enableAudio = true)
    {
        if (!File.Exists(videoPath))
        {
            throw new FileNotFoundException("Source video does not exist.", videoPath);
        }

        Width = (int)width;
        Height = (int)height;
        Pitch = Width * 4;
        frameBuffer = new byte[Pitch * Height];
        frameBufferHandle = GCHandle.Alloc(frameBuffer, GCHandleType.Pinned);

        LibVlcInitializer.EnsureInitialized();
        var options = enableAudio
            ? new[] { "--no-video-title-show", "--no-video-on-top", "--quiet" }
            : new[] { "--no-video-title-show", "--no-video-on-top", "--no-audio", "--quiet" };
        libVlc = new LibVLC(options);
        media = new Media(libVlc, new Uri(videoPath));
        mediaPlayer = new MediaPlayer(libVlc)
        {
            Mute = !enableAudio
        };

        lockCallback = Lock;
        unlockCallback = Unlock;
        displayCallback = Display;
        mediaPlayer.SetVideoFormat("RV32", width, height, (uint)Pitch);
        mediaPlayer.SetVideoCallbacks(lockCallback, unlockCallback, displayCallback);
        mediaPlayer.TimeChanged += (_, args) => RaisePositionChanged(args.Time, mediaPlayer.Length);
        mediaPlayer.LengthChanged += (_, args) => RaisePositionChanged(mediaPlayer.Time, args.Length);
        mediaPlayer.EndReached += (_, _) => HandleEndReached();
    }

    public event EventHandler? FrameReady;

    public event EventHandler? PlaybackEnded;

    public event EventHandler<VideoPlaybackPosition>? PositionChanged;

    public int Width { get; }

    public int Height { get; }

    public int Pitch { get; }

    public bool IsPlaying => mediaPlayer.IsPlaying;

    public bool HasEnded => hasEnded;

    public long DurationMilliseconds => Math.Max(0, mediaPlayer.Length);

    public long CurrentMilliseconds => Math.Max(0, mediaPlayer.Time);

    public bool Play()
    {
        ThrowIfDisposed();
        if (hasEnded)
        {
            mediaPlayer.Stop();
            hasStarted = false;
            hasEnded = false;
            RaisePositionChanged(0, mediaPlayer.Length);
        }

        if (hasStarted)
        {
            return mediaPlayer.Play();
        }

        hasStarted = mediaPlayer.Play(media);
        return hasStarted;
    }

    public void Pause()
    {
        if (!disposed)
        {
            mediaPlayer.Pause();
        }
    }

    public void Stop()
    {
        if (!disposed)
        {
            mediaPlayer.Stop();
            hasStarted = false;
            hasEnded = false;
            RaisePositionChanged(0, mediaPlayer.Length);
        }
    }

    public void SeekToMilliseconds(long milliseconds)
    {
        if (disposed)
        {
            return;
        }

        var duration = DurationMilliseconds;
        if (duration <= 0)
        {
            return;
        }

        mediaPlayer.Time = Math.Clamp(milliseconds, 0, duration);
        hasEnded = false;
        RaisePositionChanged(mediaPlayer.Time, duration);
    }

    public async Task SaveFrameAsync(string outputPath, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!Play())
        {
            throw new NotSupportedException("The video decoder could not start playback.");
        }

        await WaitForFirstFrameAsync(cancellationToken);
        Stop();
        var outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        using var bitmap = CreateSkBitmapSnapshot();
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality: 86)
            ?? throw new NotSupportedException("The video frame could not be encoded.");
        using var stream = File.Create(outputPath);
        data.SaveTo(stream);
    }

    public byte[] CopyFrame()
    {
        lock (frameLock)
        {
            return frameBuffer.ToArray();
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        mediaPlayer.Stop();
        mediaPlayer.Dispose();
        media.Dispose();
        libVlc.Dispose();
        frameBufferHandle.Free();
    }

    private async Task WaitForFirstFrameAsync(CancellationToken cancellationToken)
    {
        var timeout = Task.Delay(FirstFrameTimeout, cancellationToken);
        var completed = await Task.WhenAny(firstFrame.Task, timeout);
        if (completed == firstFrame.Task)
        {
            return;
        }

        throw new TimeoutException("Timed out waiting for video frame output.");
    }

    private SKBitmap CreateSkBitmapSnapshot()
    {
        var imageInfo = new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var bitmap = new SKBitmap(imageInfo);
        lock (frameLock)
        {
            Marshal.Copy(frameBuffer, 0, bitmap.GetPixels(), frameBuffer.Length);
        }

        return bitmap;
    }

    private IntPtr Lock(IntPtr opaque, IntPtr planes)
    {
        Marshal.WriteIntPtr(planes, frameBufferHandle.AddrOfPinnedObject());
        return IntPtr.Zero;
    }

    private void Unlock(IntPtr opaque, IntPtr picture, IntPtr planes)
    {
    }

    private void Display(IntPtr opaque, IntPtr picture)
    {
        firstFrame.TrySetResult();
        FrameReady?.Invoke(this, EventArgs.Empty);
    }

    private void RaisePositionChanged(long currentMilliseconds, long durationMilliseconds)
    {
        PositionChanged?.Invoke(
            this,
            new VideoPlaybackPosition(
                Math.Max(0, currentMilliseconds),
                Math.Max(0, durationMilliseconds)));
    }

    private void HandleEndReached()
    {
        hasEnded = true;
        hasStarted = true;
        var duration = DurationMilliseconds;
        RaisePositionChanged(duration, duration);
        PlaybackEnded?.Invoke(this, EventArgs.Empty);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
    }
}

public sealed record VideoPlaybackPosition(long CurrentMilliseconds, long DurationMilliseconds);
