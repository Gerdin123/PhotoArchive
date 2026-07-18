using LibVLCSharp.Shared;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace PhotoArchive.Infrastructure.Thumbnails;

public sealed class LibVlcVideoFrameExtractor : IDisposable
{
    private static readonly TimeSpan FirstFrameTimeout = TimeSpan.FromSeconds(8);
    private static readonly object InitializationSync = new();
    private static bool initialized;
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
    private bool disposed;

    public LibVlcVideoFrameExtractor(string videoPath, uint width = 480, uint height = 270)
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

        EnsureInitialized();
        libVlc = new LibVLC("--no-video-title-show", "--no-video-on-top", "--no-audio", "--quiet");
        media = new Media(libVlc, new Uri(videoPath));
        mediaPlayer = new MediaPlayer(libVlc)
        {
            Mute = true
        };

        lockCallback = Lock;
        unlockCallback = Unlock;
        displayCallback = Display;
        mediaPlayer.SetVideoFormat("RV32", width, height, (uint)Pitch);
        mediaPlayer.SetVideoCallbacks(lockCallback, unlockCallback, displayCallback);
    }

    private int Width { get; }

    private int Height { get; }

    private int Pitch { get; }

    public async Task SaveFrameAsync(string outputPath, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!mediaPlayer.Play(media))
        {
            throw new NotSupportedException("The video decoder could not start playback.");
        }

        await WaitForFirstFrameAsync(cancellationToken);
        mediaPlayer.Stop();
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

    private static void EnsureInitialized()
    {
        if (initialized)
        {
            return;
        }

        lock (InitializationSync)
        {
            if (initialized)
            {
                return;
            }

            LibVLCSharp.Shared.Core.Initialize();
            initialized = true;
        }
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
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
    }
}
