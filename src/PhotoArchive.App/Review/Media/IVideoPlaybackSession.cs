namespace PhotoArchive.App.Review;

/// <summary>Events may arrive on decoder threads. Dispatch operations and disposal outside those callbacks.</summary>
public interface IVideoPlaybackSession : IDisposable
{
    event EventHandler? FrameReady;
    event EventHandler? PlaybackEnded;
    event EventHandler<VideoPlaybackPosition>? PositionChanged;
    event EventHandler<VideoPlaybackFailure>? PlaybackFailed;
    int Width { get; }
    int Height { get; }
    bool HasEnded { get; }
    bool Play();
    void Pause();
    bool SeekToMilliseconds(long milliseconds);
    /// <summary>Returns a tightly packed BGRA frame; video pixels are opaque.</summary>
    byte[] CopyFrame();
}

public sealed record VideoPlaybackFailure(string Message);
public sealed record VideoDisplayFrame(int Width, int Height, byte[] Pixels);
