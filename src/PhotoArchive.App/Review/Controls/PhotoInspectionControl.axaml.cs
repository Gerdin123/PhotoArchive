using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace PhotoArchive.App.Review;

public sealed partial class PhotoInspectionControl : UserControl
{
    private readonly PhotoInspectionViewModel? viewModel;
    private WriteableBitmap? bitmap;
    private ImagePixelRegion? renderedRegion;
    private IPointer? dragPointer;
    private Point dragPosition;
    private Task? openingTask;

    public PhotoInspectionControl() => InitializeComponent();

    public PhotoInspectionControl(string path) : this()
    {
        SourcePath = path;
        viewModel = new PhotoInspectionViewModel(path);
        DataContext = viewModel;
        viewModel.FrameAvailable += DisplayFrame;
        viewModel.PropertyChanged += ViewModelPropertyChanged;
        ImageViewport.SizeChanged += (_, _) => ResizeViewport();
        ImageViewport.PointerWheelChanged += OnWheel;
        ImageViewport.PointerPressed += OnPress;
        ImageViewport.PointerMoved += OnMove;
        ImageViewport.PointerReleased += (_, args) => EndDrag(args.Pointer);
        ImageViewport.PointerCaptureLost += (_, _) => dragPointer = null;
        AttachedToVisualTree += async (_, _) =>
        {
            ResizeViewport();
            openingTask = viewModel.OpenAsync();
            await openingTask;
        };
        DetachedFromVisualTree += async (_, _) =>
        {
            await CloseAsync();
        };
    }

    public string? SourcePath { get; }

    public async Task CloseAsync()
    {
        if (dragPointer is { } pointer) EndDrag(pointer);
        RegionImage.Source = null;
        bitmap?.Dispose(); bitmap = null; renderedRegion = null;
        var opening = openingTask;
        if (viewModel is not null) await viewModel.CloseAsync();
        if (opening is not null) await opening;
        if (ReferenceEquals(openingTask, opening)) openingTask = null;
    }

    private void ResizeViewport() => viewModel?.Resize(ImageViewport.Bounds.Width, ImageViewport.Bounds.Height,
        TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);

    private void OnWheel(object? sender, PointerWheelEventArgs args)
    {
        if (viewModel?.IsReady != true || args.Delta.Y == 0)
        {
            return;
        }

        var anchor = args.GetPosition(ImageViewport);
        viewModel.ZoomAt(Math.Pow(1.25, args.Delta.Y), anchor.X, anchor.Y);
        args.Handled = true;
    }

    private void OnPress(object? sender, PointerPressedEventArgs args)
    {
        if (viewModel?.IsReady != true || !args.GetCurrentPoint(ImageViewport).Properties.IsLeftButtonPressed)
        {
            return;
        }

        dragPointer = args.Pointer;
        dragPosition = args.GetPosition(ImageViewport);
        args.Pointer.Capture(ImageViewport);
        args.Handled = true;
    }

    private void OnMove(object? sender, PointerEventArgs args)
    {
        if (!ReferenceEquals(args.Pointer, dragPointer))
        {
            return;
        }

        var position = args.GetPosition(ImageViewport);
        viewModel?.Pan(position.X - dragPosition.X, position.Y - dragPosition.Y);
        dragPosition = position;
        args.Handled = true;
    }

    private void EndDrag(IPointer pointer)
    {
        if (ReferenceEquals(pointer, dragPointer))
        {
            dragPointer = null;
            pointer.Capture(null);
        }
    }

    private void ViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PhotoInspectionViewModel.Transform))
        {
            PositionFrame();
        }
    }

    private void DisplayFrame(ImageInspectionFrame frame)
    {
        var request = frame.Request;
        var replacement = new WriteableBitmap(new PixelSize(request.OutputWidth, request.OutputHeight),
            new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        try
        {
            using var target = replacement.Lock();
            var sourceStride = request.OutputWidth * 4;
            if (target.RowBytes == sourceStride)
            {
                Marshal.Copy(frame.BgraPixels, 0, target.Address, frame.BgraPixels.Length);
            }
            else
            {
                for (var row = 0; row < request.OutputHeight; row++)
                {
                    Marshal.Copy(frame.BgraPixels, row * sourceStride, target.Address + row * target.RowBytes, sourceStride);
                }
            }
        }
        catch
        {
            replacement.Dispose();
            throw;
        }

        var previous = bitmap;
        bitmap = replacement;
        renderedRegion = request.Region;
        RegionImage.Source = replacement;
        PositionFrame();
        previous?.Dispose();
    }

    private void PositionFrame()
    {
        if (viewModel is null || renderedRegion is not { } region)
        {
            return;
        }

        var transform = viewModel.Transform;
        Canvas.SetLeft(RegionImage, transform.X + region.X * transform.Scale);
        Canvas.SetTop(RegionImage, transform.Y + region.Y * transform.Scale);
        RegionImage.Width = region.Width * transform.Scale;
        RegionImage.Height = region.Height * transform.Scale;
    }
}
