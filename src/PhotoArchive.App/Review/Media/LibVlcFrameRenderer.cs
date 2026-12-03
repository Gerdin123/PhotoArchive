using LibVLCSharp.Shared;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace PhotoArchive.App.Review;

public sealed class LibVlcFrameRenderer : IVideoPlaybackSession
{
    private static readonly TimeSpan FirstFrameTimeout = TimeSpan.FromSeconds(8);
    private readonly SemaphoreSlim frameGate = new(1, 1);
    private readonly LibVLC libVlc = null!;
    private readonly Media media = null!;
    private readonly MediaPlayer mediaPlayer = null!;
    private readonly MediaPlayer.LibVLCVideoLockCb lockCallback;
    private readonly MediaPlayer.LibVLCVideoUnlockCb unlockCallback;
    private readonly MediaPlayer.LibVLCVideoDisplayCb displayCallback;
    private IntPtr frameAllocation;
    private IntPtr framePointer;
    private readonly TaskCompletionSource firstFrame =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool hasStarted;
    private volatile bool hasEnded;
    private volatile bool disposed;
    private int disposalStarted;

    public LibVlcFrameRenderer(string videoPath, uint width = 480, uint height = 270, bool enableAudio = true)
    {
        if (!File.Exists(videoPath))
        {
            throw new FileNotFoundException("Source video does not exist.", videoPath);
        }

        if (width is 0 or > 4096 || height is 0 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(width), "Video frame dimensions must be between 1 and 4096 pixels.");
        Width = (int)width;
        Height = (int)height;
        Pitch = (Width * 4 + 31) & ~31;
        lockCallback = Lock;
        unlockCallback = Unlock;
        displayCallback = Display;
        try
        {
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

            // LibVLC requires planes aligned to 32 bytes. A pinned managed array does not guarantee this.
            frameAllocation = Marshal.AllocHGlobal(checked(Pitch * Height + 31));
            framePointer = new IntPtr((frameAllocation.ToInt64() + 31) & ~31L);
            Marshal.Copy(new byte[Pitch * Height], 0, framePointer, Pitch * Height);
            mediaPlayer.SetVideoFormat("RV32", width, height, (uint)Pitch);
            mediaPlayer.SetVideoCallbacks(lockCallback, unlockCallback, displayCallback);
            mediaPlayer.TimeChanged += (_, args) => RaisePositionChanged(args.Time, mediaPlayer.Length);
            mediaPlayer.LengthChanged += (_, args) => RaisePositionChanged(mediaPlayer.Time, args.Length);
            mediaPlayer.EndReached += (_, _) => HandleEndReached();
            mediaPlayer.EncounteredError += (_, _) =>
            {
                if (!disposed) PlaybackFailed?.Invoke(this, new VideoPlaybackFailure("LibVLC reported a decoding or playback error."));
            };
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public event EventHandler? FrameReady;

    public event EventHandler? PlaybackEnded;

    public event EventHandler<VideoPlaybackPosition>? PositionChanged;
    public event EventHandler<VideoPlaybackFailure>? PlaybackFailed;

    public int Width { get; }

    public int Height { get; }

    public int Pitch { get; }

    public bool IsPlaying => mediaPlayer.IsPlaying;

    public bool HasEnded => hasEnded;

    public long DurationMilliseconds => Math.Max(0, mediaPlayer.Length);

    public long CurrentMilliseconds => Math.Max(0, mediaPlayer.Time);
    public bool AudioEnabled => !mediaPlayer.Mute;
    public int AudioTrackCount => mediaPlayer.AudioTrackCount;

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
            mediaPlayer.SetPause(true);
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

    public bool SeekToMilliseconds(long milliseconds)
    {
        if (disposed)
        {
            return false;
        }

        var duration = DurationMilliseconds;
        if (duration <= 0 || !mediaPlayer.IsSeekable)
        {
            return false;
        }

        mediaPlayer.Time = Math.Clamp(milliseconds, 0, duration);
        hasEnded = false;
        RaisePositionChanged(mediaPlayer.Time, duration);
        return true;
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
        frameGate.Wait();
        try
        {
            ThrowIfDisposed();
            var pixels = new byte[Width * Height * 4];
            for (var row = 0; row < Height; row++)
                Marshal.Copy(framePointer + row * Pitch, pixels, row * Width * 4, Width * 4);
            return pixels;
        }
        finally { frameGate.Release(); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposalStarted, 1) != 0)
        {
            return;
        }

        disposed = true;
        firstFrame.TrySetCanceled();
        try { mediaPlayer?.Stop(); }
        finally
        {
            try { mediaPlayer?.Dispose(); }
            finally
            {
                try { media?.Dispose(); }
                finally
                {
                    try { libVlc?.Dispose(); }
                    finally
                    {
                        frameGate.Wait();
                        try
                        {
                            if (frameAllocation != IntPtr.Zero) Marshal.FreeHGlobal(frameAllocation);
                            frameAllocation = IntPtr.Zero;
                            framePointer = IntPtr.Zero;
                        }
                        finally { frameGate.Release(); }
                    }
                }
            }
        }
    }

    private async Task WaitForFirstFrameAsync(CancellationToken cancellationToken)
    {
        await firstFrame.Task.WaitAsync(FirstFrameTimeout, cancellationToken);
    }

    private SKBitmap CreateSkBitmapSnapshot()
    {
        var imageInfo = new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var bitmap = new SKBitmap(imageInfo);
        var pixels = CopyFrame();
        Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);

        return bitmap;
    }

    private IntPtr Lock(IntPtr opaque, IntPtr planes)
    {
        frameGate.Wait();
        Marshal.WriteIntPtr(planes, framePointer);
        return IntPtr.Zero;
    }

    private void Unlock(IntPtr opaque, IntPtr picture, IntPtr planes)
    {
        frameGate.Release();
    }

    private void Display(IntPtr opaque, IntPtr picture)
    {
        if (disposed) return;
        firstFrame.TrySetResult();
        FrameReady?.Invoke(this, EventArgs.Empty);
    }

    private void RaisePositionChanged(long currentMilliseconds, long durationMilliseconds)
    {
        if (disposed) return;
        PositionChanged?.Invoke(
            this,
            new VideoPlaybackPosition(
                Math.Max(0, currentMilliseconds),
                Math.Max(0, durationMilliseconds), mediaPlayer.IsSeekable));
    }

    private void HandleEndReached()
    {
        if (disposed) return;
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

public sealed record VideoPlaybackPosition(long CurrentMilliseconds, long DurationMilliseconds, bool CanSeek = true);
