using System.Windows.Input;
using PhotoArchive.App.Diagnostics;

namespace PhotoArchive.App.Review;

public enum VideoPlaybackState { Ready, Starting, Playing, Paused, Ended, Failed, Disposed }

public sealed class VideoPlayerViewModel : ObservableViewModel, IDisposable
{
    private readonly string path;
    private readonly Func<string, IVideoPlaybackSession> createSession;
    private readonly Action<Action> dispatch;
    private readonly TimeProvider timeProvider;
    private readonly TimeSpan startupTimeout;
    private IVideoPlaybackSession? session;
    private ITimer? startupTimer;
    private VideoPlaybackState state;
    private VideoPlaybackPosition position = new(0, 0, false);
    private string errorMessage = string.Empty;
    private int framePending;

    public VideoPlayerViewModel(string path, Func<string, IVideoPlaybackSession>? createSession = null,
        Action<Action>? dispatch = null, TimeProvider? timeProvider = null, TimeSpan? startupTimeout = null)
    {
        this.path = path;
        this.createSession = createSession ?? (source => new LibVlcFrameRenderer(source, 640, 360));
        this.dispatch = dispatch ?? (action => Avalonia.Threading.Dispatcher.UIThread.Post(action));
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.startupTimeout = startupTimeout ?? TimeSpan.FromSeconds(8);
        if (this.startupTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(startupTimeout));
        TogglePlaybackCommand = new RelayCommand(_ => TogglePlayback(), _ => State is not (VideoPlaybackState.Starting or VideoPlaybackState.Disposed));
    }

    public event EventHandler<VideoDisplayFrame>? FrameAvailable;
    public event EventHandler? PosterRequested;
    public ICommand TogglePlaybackCommand { get; }
    public VideoPlaybackState State => state;
    public string PlaybackAction => State switch
    {
        VideoPlaybackState.Playing => "Pause",
        VideoPlaybackState.Ended => "Play again",
        VideoPlaybackState.Failed => "Retry playback",
        _ => "Play"
    };
    public string FileName => Path.GetFileName(path);
    public string ErrorMessage => errorMessage;
    public bool HasError => errorMessage.Length > 0;
    public bool CanSeek => position.DurationMilliseconds > 0 && position.CanSeek && State is VideoPlaybackState.Playing or VideoPlaybackState.Paused;
    public long DurationMilliseconds => position.DurationMilliseconds;
    public long CurrentMilliseconds => position.CurrentMilliseconds;
    public string DurationText => $"{FormatTime(CurrentMilliseconds)} / {(DurationMilliseconds > 0 ? FormatTime(DurationMilliseconds) : "--:--")}";
    public bool HasStatusText => StatusText.Length > 0;
    public string StatusText => State switch
    {
        VideoPlaybackState.Starting => "Opening video…",
        VideoPlaybackState.Playing => "Playing",
        VideoPlaybackState.Paused => "Paused",
        VideoPlaybackState.Ended => "Playback ended",
        VideoPlaybackState.Disposed => string.Empty,
        _ => string.Empty
    };

    public void TogglePlayback()
    {
        if (State is VideoPlaybackState.Disposed or VideoPlaybackState.Starting) return;
        try
        {
            if (State == VideoPlaybackState.Playing && session is not null)
            {
                session.Pause();
                SetState(VideoPlaybackState.Paused);
                return;
            }
            if (session is null)
            {
                session = createSession(path);
                session.FrameReady += SessionFrameReady;
                session.PlaybackEnded += SessionEnded;
                session.PositionChanged += SessionPositionChanged;
                session.PlaybackFailed += SessionFailed;
            }
            SetError(string.Empty);
            var resuming = State == VideoPlaybackState.Paused;
            SetState(resuming ? VideoPlaybackState.Playing : VideoPlaybackState.Starting);
            if (!session.Play())
            {
                Fail("Video playback failed. Click the video to retry.");
                return;
            }
            if (!resuming && State == VideoPlaybackState.Starting)
            {
                var activeSession = session;
                startupTimer?.Dispose();
                startupTimer = timeProvider.CreateTimer(_ => dispatch(() =>
                {
                    if (ReferenceEquals(session, activeSession) && State == VideoPlaybackState.Starting)
                        Fail("No video frames were received. The file may be corrupt or require an unavailable codec. Click the video to retry.");
                }), null, startupTimeout, Timeout.InfiniteTimeSpan);
            }
        }
        catch (Exception exception)
        {
            Fail(exception is FileNotFoundException
                ? "Video file is missing. Click the video to retry."
                : "Video playback is unavailable. The file may be corrupt or require an unavailable codec. Click the video to retry.", exception);
        }
    }

    public bool SeekToMilliseconds(long milliseconds)
    {
        if (!CanSeek || session is null) return false;
        try
        {
            if (session.SeekToMilliseconds(Math.Clamp(milliseconds, 0, DurationMilliseconds))) return true;
            Fail("The video could not seek to that position. Click the video to retry.");
        }
        catch (Exception exception) { Fail("The video could not seek to that position. Click the video to retry.", exception); }
        return false;
    }

    private void SessionFrameReady(object? sender, EventArgs args)
    {
        if (sender is not IVideoPlaybackSession source || Interlocked.CompareExchange(ref framePending, 1, 0) != 0) return;
        dispatch(() =>
        {
            try
            {
                if (!ReferenceEquals(session, source) || State is not (VideoPlaybackState.Starting or VideoPlaybackState.Playing or VideoPlaybackState.Paused)) return;
                var pixels = source.CopyFrame();
                startupTimer?.Dispose();
                startupTimer = null;
                if (State == VideoPlaybackState.Starting) SetState(VideoPlaybackState.Playing);
                FrameAvailable?.Invoke(this, new VideoDisplayFrame(source.Width, source.Height, pixels));
            }
            catch (Exception exception) { Fail("Video playback failed. Click the video to retry.", exception); }
            finally { Interlocked.Exchange(ref framePending, 0); }
        });
    }

    private void SessionEnded(object? sender, EventArgs args) => dispatch(() =>
    {
        if (!ReferenceEquals(sender, session) || session is null || !session.HasEnded) return;
        startupTimer?.Dispose();
        startupTimer = null;
        SetState(VideoPlaybackState.Ended);
    });

    private void SessionPositionChanged(object? sender, VideoPlaybackPosition value) => dispatch(() =>
    {
        if (!ReferenceEquals(sender, session) || session is null) return;
        var duration = Math.Max(0, value.DurationMilliseconds);
        position = value with { DurationMilliseconds = duration, CurrentMilliseconds = Math.Clamp(value.CurrentMilliseconds, 0, duration) };
        NotifyPosition();
    });

    private void SessionFailed(object? sender, VideoPlaybackFailure error) => dispatch(() =>
    {
        if (ReferenceEquals(sender, session) && session is not null)
            Fail("Video playback failed. Click the video to retry.", new InvalidOperationException(error.Message));
    });

    private void Fail(string message, Exception? exception = null)
    {
        if (State == VideoPlaybackState.Disposed) return;
        AppLog.Current.Warning(nameof(VideoPlayerViewModel), $"Playback failed for '{path}': {exception?.Message ?? message}");
        ReleaseSession();
        SetError(message);
        position = new(0, 0, false);
        SetState(VideoPlaybackState.Failed);
        NotifyPosition();
        PosterRequested?.Invoke(this, EventArgs.Empty);
    }

    private void SetError(string value)
    {
        errorMessage = value;
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
    }

    private void SetState(VideoPlaybackState value)
    {
        state = value;
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(PlaybackAction));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasStatusText));
        OnPropertyChanged(nameof(CanSeek));
        ((RelayCommand)TogglePlaybackCommand).RaiseCanExecuteChanged();
    }

    private void NotifyPosition()
    {
        OnPropertyChanged(nameof(DurationMilliseconds));
        OnPropertyChanged(nameof(CurrentMilliseconds));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(CanSeek));
    }

    private void ReleaseSession()
    {
        startupTimer?.Dispose();
        startupTimer = null;
        var previous = session;
        session = null;
        if (previous is null) return;
        previous.FrameReady -= SessionFrameReady;
        previous.PlaybackEnded -= SessionEnded;
        previous.PositionChanged -= SessionPositionChanged;
        previous.PlaybackFailed -= SessionFailed;
        try { previous.Dispose(); }
        catch (Exception error) { AppLog.Current.Warning(nameof(VideoPlayerViewModel), $"Video session disposal failed: {error.Message}"); }
    }

    public void Dispose()
    {
        if (State == VideoPlaybackState.Disposed) return;
        SetState(VideoPlaybackState.Disposed);
        ReleaseSession();
        FrameAvailable = null;
        PosterRequested = null;
    }

    private static string FormatTime(long milliseconds)
    {
        var value = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        return value.TotalHours >= 1 ? $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}" : $"{value.Minutes:00}:{value.Seconds:00}";
    }
}
