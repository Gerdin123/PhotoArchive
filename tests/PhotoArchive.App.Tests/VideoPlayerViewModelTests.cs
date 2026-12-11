using PhotoArchive.App.Review;

namespace PhotoArchive.App.Tests;

public sealed class VideoPlayerViewModelTests
{
    [Fact]
    public void Starts_lazily_toggles_pause_and_replays_after_end()
    {
        var session = new FakeSession();
        var created = 0;
        using var model = new VideoPlayerViewModel("fixture.mp4", _ => { created++; return session; }, action => action());
        Assert.Equal(0, created);
        Assert.Equal(VideoPlaybackState.Ready, model.State);
        model.TogglePlayback();
        Assert.Equal(VideoPlaybackState.Starting, model.State);
        Assert.False(model.TogglePlaybackCommand.CanExecute(null));
        session.EmitFrame();
        Assert.Equal(VideoPlaybackState.Playing, model.State);
        model.TogglePlayback();
        Assert.Equal(VideoPlaybackState.Paused, model.State);
        Assert.Equal(1, session.PauseCalls);
        model.TogglePlayback();
        Assert.Equal(VideoPlaybackState.Playing, model.State);
        session.EmitPosition(5000, 5000);
        session.EmitEnd();
        Assert.Equal(VideoPlaybackState.Ended, model.State);
        Assert.False(model.CanSeek);
        Assert.Equal("Play again", model.PlaybackAction);
        model.TogglePlayback();
        session.EmitFrame();
        Assert.Equal(VideoPlaybackState.Playing, model.State);
        Assert.Equal(3, session.PlayCalls);
        Assert.Equal(1, created);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Decoder_errors_release_the_session_restore_the_poster_and_allow_retry(bool synchronous)
    {
        var failed = new FakeSession { PlayResult = !synchronous };
        var retry = new FakeSession();
        var sessions = new Queue<FakeSession>([failed, retry]);
        using var model = new VideoPlayerViewModel("fixture.avi", _ => sessions.Dequeue(), action => action());
        var posters = 0;
        model.PosterRequested += (_, _) => posters++;
        model.TogglePlayback();
        if (!synchronous) failed.EmitError();
        Assert.Equal(VideoPlaybackState.Failed, model.State);
        Assert.True(model.HasError);
        Assert.Contains("retry", model.ErrorMessage);
        Assert.Equal(1, posters);
        Assert.Equal(1, failed.DisposeCalls);
        Assert.Equal(0, failed.Subscribers);
        model.TogglePlayback();
        retry.EmitFrame();
        Assert.Equal(VideoPlaybackState.Playing, model.State);
        Assert.False(model.HasError);
        Assert.Equal(0, retry.DisposeCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Missing_source_or_native_codec_can_be_retried(bool missingFile)
    {
        var attempts = 0;
        var retry = new FakeSession();
        using var model = new VideoPlayerViewModel("fixture.mp4", _ =>
        {
            if (attempts++ == 0) throw missingFile ? new FileNotFoundException() : new DllNotFoundException();
            return retry;
        }, action => action());
        model.TogglePlayback();
        Assert.Equal(VideoPlaybackState.Failed, model.State);
        Assert.Contains(missingFile ? "missing" : "codec", model.ErrorMessage);
        model.TogglePlayback();
        retry.EmitFrame();
        Assert.False(model.HasError);
        Assert.Equal(VideoPlaybackState.Playing, model.State);
    }

    [Fact]
    public void First_frame_timeout_is_cancelled_on_success_and_cannot_affect_a_retry()
    {
        var clock = new ManualClock();
        var first = new FakeSession();
        var retry = new FakeSession();
        var sessions = new Queue<FakeSession>([first, retry]);
        using var model = new VideoPlayerViewModel("fixture.mp4", _ => sessions.Dequeue(), action => action(), clock);
        model.TogglePlayback();
        clock.FireTimers();
        Assert.Equal(VideoPlaybackState.Failed, model.State);
        Assert.Contains("No video frames", model.ErrorMessage);
        Assert.Equal(1, first.DisposeCalls);
        model.TogglePlayback();
        retry.EmitFrame();
        clock.FireTimers();
        Assert.Equal(VideoPlaybackState.Playing, model.State);
        Assert.False(model.HasError);
    }

    [Fact]
    public void First_frame_arriving_synchronously_does_not_leave_a_timeout_armed()
    {
        var clock = new ManualClock();
        var session = new FakeSession { FrameDuringPlay = true };
        using var model = new VideoPlayerViewModel("fixture.mp4", _ => session, action => action(), clock);
        model.TogglePlayback();
        clock.FireTimers();
        Assert.Equal(VideoPlaybackState.Playing, model.State);
    }

    [Fact]
    public void Frame_queue_is_bounded_and_late_events_from_a_disposed_session_are_ignored()
    {
        var queued = new Queue<Action>();
        var session = new FakeSession();
        var model = new VideoPlayerViewModel("fixture.mp4", _ => session, queued.Enqueue);
        var frames = 0;
        model.FrameAvailable += (_, _) => frames++;
        model.TogglePlayback();
        var lateError = session.CaptureError();
        for (var index = 0; index < 1000; index++) session.EmitFrame();
        Assert.Single(queued);
        Assert.Equal(0, session.CopyCalls);
        queued.Dequeue()();
        Assert.Equal(1, frames);
        Assert.Equal(1, session.CopyCalls);
        session.EmitFrame();
        session.EmitPosition(2000, 5000);
        model.Dispose();
        model.Dispose();
        lateError();
        while (queued.TryDequeue(out var callback)) callback();
        Assert.Equal(1, frames);
        Assert.Equal(1, session.DisposeCalls);
        Assert.Equal(0, session.Subscribers);
        Assert.Equal(VideoPlaybackState.Disposed, model.State);
        Assert.False(model.TogglePlaybackCommand.CanExecute(null));
        model.TogglePlayback();
        Assert.Equal(1, session.PlayCalls);
    }

    [Fact]
    public void Old_errors_queued_before_retry_do_not_fail_the_new_session()
    {
        var queued = new Queue<Action>();
        var failed = new FakeSession();
        var retry = new FakeSession();
        var sessions = new Queue<FakeSession>([failed, retry]);
        using var model = new VideoPlayerViewModel("fixture.mp4", _ => sessions.Dequeue(), queued.Enqueue);
        model.TogglePlayback();
        failed.EmitError();
        failed.EmitError();
        queued.Dequeue()();
        model.TogglePlayback();
        retry.EmitFrame();
        while (queued.TryDequeue(out var callback)) callback();
        Assert.Equal(VideoPlaybackState.Playing, model.State);
        Assert.Equal(0, retry.DisposeCalls);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(2500, 2500)]
    [InlineData(long.MaxValue, 5000)]
    public void Seeking_clamps_to_duration_and_keeps_playback_state(long requested, long expected)
    {
        var session = new FakeSession();
        using var model = new VideoPlayerViewModel("fixture.mp4", _ => session, action => action());
        Assert.False(model.SeekToMilliseconds(1000));
        model.TogglePlayback();
        session.EmitFrame();
        session.EmitPosition(1000, 5000);
        Assert.True(model.CanSeek);
        Assert.True(model.SeekToMilliseconds(requested));
        Assert.Equal(expected, session.LastSeek);
        Assert.Equal(VideoPlaybackState.Playing, model.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_seek_preserves_retry_and_releases_native_resources(bool throws)
    {
        var session = new FakeSession { SeekResult = false, ThrowOnSeek = throws };
        using var model = new VideoPlayerViewModel("fixture.mp4", _ => session, action => action());
        model.TogglePlayback();
        session.EmitFrame();
        session.EmitPosition(1000, 5000);
        Assert.False(model.SeekToMilliseconds(2500));
        Assert.Equal(VideoPlaybackState.Failed, model.State);
        Assert.Contains("seek", model.ErrorMessage);
        Assert.Equal(1, session.DisposeCalls);
        Assert.False(model.CanSeek);
        Assert.Equal("00:00 / --:--", model.DurationText);
    }

    [Fact]
    public void Malformed_positions_and_non_seekable_media_do_not_enable_scrubbing()
    {
        var session = new FakeSession();
        using var model = new VideoPlayerViewModel("fixture.mp4", _ => session, action => action());
        model.TogglePlayback();
        session.EmitFrame();
        session.EmitPosition(-500, -100);
        Assert.Equal("00:00 / --:--", model.DurationText);
        Assert.False(model.CanSeek);
        session.EmitPosition(100000, 5000, false);
        Assert.Equal(5000, model.CurrentMilliseconds);
        Assert.False(model.CanSeek);
        session.EmitPosition(3661000, 3661000);
        Assert.Equal("01:01:01 / 01:01:01", model.DurationText);
    }

    [Fact]
    public void A_frame_copy_failure_returns_to_the_poster()
    {
        var session = new FakeSession { ThrowOnCopy = true };
        using var model = new VideoPlayerViewModel("fixture.mp4", _ => session, action => action());
        model.TogglePlayback();
        session.EmitFrame();
        Assert.Equal(VideoPlaybackState.Failed, model.State);
        Assert.Equal(1, session.DisposeCalls);
    }

    private sealed class FakeSession : IVideoPlaybackSession
    {
        public event EventHandler? FrameReady;
        public event EventHandler? PlaybackEnded;
        public event EventHandler<VideoPlaybackPosition>? PositionChanged;
        public event EventHandler<VideoPlaybackFailure>? PlaybackFailed;
        public int Width => 2;
        public int Height => 2;
        public bool HasEnded { get; private set; }
        public bool PlayResult { get; init; } = true;
        public bool SeekResult { get; init; } = true;
        public bool ThrowOnSeek { get; init; }
        public bool ThrowOnCopy { get; init; }
        public bool FrameDuringPlay { get; init; }
        public int PlayCalls { get; private set; }
        public int PauseCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public int CopyCalls { get; private set; }
        public long LastSeek { get; private set; }
        public int Subscribers => (FrameReady?.GetInvocationList().Length ?? 0) + (PlaybackEnded?.GetInvocationList().Length ?? 0)
            + (PositionChanged?.GetInvocationList().Length ?? 0) + (PlaybackFailed?.GetInvocationList().Length ?? 0);
        public bool Play() { PlayCalls++; HasEnded = false; if (FrameDuringPlay) EmitFrame(); return PlayResult; }
        public void Pause() => PauseCalls++;
        public bool SeekToMilliseconds(long value) { LastSeek = value; if (ThrowOnSeek) throw new InvalidOperationException(); return SeekResult; }
        public byte[] CopyFrame() { CopyCalls++; if (ThrowOnCopy) throw new InvalidOperationException(); return new byte[16]; }
        public void Dispose() => DisposeCalls++;
        public void EmitFrame() => FrameReady?.Invoke(this, EventArgs.Empty);
        public void EmitPosition(long current, long duration, bool seekable = true) => PositionChanged?.Invoke(this, new(current, duration, seekable));
        public void EmitEnd() { HasEnded = true; PlaybackEnded?.Invoke(this, EventArgs.Empty); }
        public void EmitError() => PlaybackFailed?.Invoke(this, new("fixture decoder error"));
        public Action CaptureError() { var handler = PlaybackFailed; return () => handler?.Invoke(this, new("late error")); }
    }

    private sealed class ManualClock : TimeProvider
    {
        private readonly List<ManualTimer> timers = [];
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(() => callback(state));
            timers.Add(timer);
            return timer;
        }
        public void FireTimers() { foreach (var timer in timers.ToArray()) timer.Fire(); }
        private sealed class ManualTimer(Action callback) : ITimer
        {
            private bool disposed;
            public bool Change(TimeSpan dueTime, TimeSpan period) => !disposed;
            public void Fire() { if (!disposed) callback(); }
            public void Dispose() => disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
