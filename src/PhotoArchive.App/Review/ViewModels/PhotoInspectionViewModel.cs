using System.ComponentModel;
using System.Windows.Input;
using PhotoArchive.App.Diagnostics;

namespace PhotoArchive.App.Review;

public sealed class PhotoInspectionViewModel : ObservableViewModel
{
    private readonly ImageInspectionViewport viewport = new();
    private readonly string sourcePath;
    private CancellationTokenSource? lifetime;
    private ImageInspectionSession? session;
    private ImageInspectionSession? renderingSession;
    private ImageInspectionRequest? pendingRequest;
    private ImageInspectionRequest? displayedRequest;
    private string status = ImageInspectionText.Opening;

    public PhotoInspectionViewModel(string sourcePath)
    {
        this.sourcePath = sourcePath;
        FitCommand = new RelayCommand(_ => UpdateViewport(viewport.Fit));
        ActualSizeCommand = new RelayCommand(_ => UpdateViewport(viewport.ActualSize));
        ZoomInCommand = new RelayCommand(_ => UpdateViewport(() => viewport.Zoom(1.25)));
        ZoomOutCommand = new RelayCommand(_ => UpdateViewport(() => viewport.Zoom(0.8)));
    }

    public event Action<ImageInspectionFrame>? FrameAvailable;
    public ICommand FitCommand { get; }
    public ICommand ActualSizeCommand { get; }
    public ICommand ZoomInCommand { get; }
    public ICommand ZoomOutCommand { get; }
    public ImageViewTransform Transform => viewport.Transform;
    public string ZoomText => session is null ? string.Empty : viewport.PhysicalScale.ToString("P0");
    public bool IsReady => session is not null;
    public bool IsStatusVisible => Status.Length > 0;

    public string Status
    {
        get => status;
        private set
        {
            if (SetProperty(ref status, value))
            {
                OnPropertyChanged(nameof(IsStatusVisible));
            }
        }
    }

    public async Task OpenAsync()
    {
        if (lifetime is not null)
        {
            return;
        }

        var opening = new CancellationTokenSource();
        lifetime = opening;
        var token = opening.Token;
        Status = ImageInspectionText.Opening;
        try
        {
            var opened = await ImageInspectionSession.OpenAsync(sourcePath, token);
            if (token.IsCancellationRequested || !ReferenceEquals(lifetime, opening))
            {
                await opened.DisposeAsync();
                return;
            }

            session = opened;
            OnPropertyChanged(nameof(IsReady));
            UpdateViewport(() => viewport.SetImage(opened.Width, opened.Height));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or Win32Exception or ArgumentException or NotSupportedException)
        {
            if (ReferenceEquals(lifetime, opening))
            {
                ReportDecodeFailure(error);
            }
        }
    }

    public async Task CloseAsync()
    {
        var closing = lifetime;
        var previous = session;
        lifetime = null;
        session = null;
        pendingRequest = null;
        displayedRequest = null;
        OnPropertyChanged(nameof(IsReady));
        closing?.Cancel();
        try
        {
            if (previous is not null)
            {
                await previous.DisposeAsync();
            }
        }
        finally
        {
            closing?.Dispose();
        }
    }

    public void Resize(double width, double height, double density) =>
        UpdateViewport(() => viewport.Resize(width, height, density));

    public void ZoomAt(double factor, double x, double y) =>
        UpdateViewport(() => viewport.ZoomAt(factor, x, y));

    public void Pan(double deltaX, double deltaY) =>
        UpdateViewport(() => viewport.Pan(deltaX, deltaY));

    private void UpdateViewport(Action update)
    {
        update();
        OnPropertyChanged(nameof(Transform));
        OnPropertyChanged(nameof(ZoomText));
        var current = session;
        if (current is null || lifetime is null)
        {
            return;
        }

        var request = viewport.GetRequest();
        pendingRequest = request == displayedRequest ? null : request;
        if (pendingRequest is not null && !ReferenceEquals(renderingSession, current))
        {
            _ = RenderAsync(current, lifetime.Token);
        }
    }

    private async Task RenderAsync(ImageInspectionSession current, CancellationToken token)
    {
        renderingSession = current;
        try
        {
            while (ReferenceEquals(session, current) && pendingRequest is { } request)
            {
                pendingRequest = null;
                var frame = await current.ReadAsync(request, token);
                if (!token.IsCancellationRequested && ReferenceEquals(session, current) && viewport.GetRequest() == request)
                {
                    displayedRequest = request;
                    if (pendingRequest == request)
                    {
                        pendingRequest = null;
                    }

                    FrameAvailable?.Invoke(frame);
                    Status = string.Empty;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or Win32Exception or ArgumentException or NotSupportedException)
        {
            if (ReferenceEquals(session, current))
            {
                session = null;
                OnPropertyChanged(nameof(IsReady));
                ReportDecodeFailure(error);
                await current.DisposeAsync();
            }
        }
        finally
        {
            if (ReferenceEquals(renderingSession, current))
            {
                renderingSession = null;
            }
        }
    }

    private void ReportDecodeFailure(Exception error)
    {
        AppLog.Current.Warning(nameof(PhotoInspectionViewModel), $"Could not display '{sourcePath}': {error.Message}");
        Status = ImageInspectionText.Unavailable;
    }
}

public static class ImageInspectionText
{
    public static string Fit => "Fit";
    public static string ActualSize => "1:1";
    public static string ZoomIn => "Zoom in";
    public static string ZoomOut => "Zoom out";
    public static string Opening => "Opening full-resolution image…";
    public static string Unavailable => "This image could not be opened for inspection.";
}
