using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using PhotoArchive.App.Diagnostics;

namespace PhotoArchive.App.Review;

public sealed class ImageInspectionSession : IAsyncDisposable
{
    private static readonly SemaphoreSlim WorkerSlot = new(1);
    private readonly Process process;
    private readonly WindowsChildProcessJob? job;
    private readonly DirectoryInfo cacheDirectory;
    private readonly PreprocessorOutputTail errors = new();
    private readonly Task errorDrain;
    private readonly CancellationTokenSource? monitorCancellation;
    private readonly Task? monitor;
    private readonly SemaphoreSlim requests = new(1);
    private int disposed;

    private ImageInspectionSession(Process process, DirectoryInfo cacheDirectory)
    {
        this.process = process;
        this.cacheDirectory = cacheDirectory;
        job = WindowsChildProcessJob.TryAttach(process, AppLog.Current, ImageInspectionWorker.MemoryLimitBytes);
        errorDrain = errors.ReadAsync(process.StandardError, CancellationToken.None);
        if (job is null)
        {
            monitorCancellation = new CancellationTokenSource();
            monitor = WatchMemoryAsync(monitorCancellation.Token);
        }
    }

    public int Width { get; private set; }
    public int Height { get; private set; }
    internal string CacheDirectoryPath => cacheDirectory.FullName;

    public static async Task<ImageInspectionSession> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await WorkerSlot.WaitAsync(cancellationToken);
        DirectoryInfo? cacheDirectory = null;
        Process? process = null;
        ImageInspectionSession? session = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            cacheDirectory = Directory.CreateTempSubdirectory("photoarchive-inspection-");
            process = Process.Start(CreateStartInfo()) ?? throw new IOException("Could not start the image inspection worker.");
            session = new ImageInspectionSession(process, cacheDirectory);
            await session.SendAsync(Path.GetFullPath(path), cancellationToken);
            await session.SendAsync(cacheDirectory.FullName, cancellationToken);
            var protocol = await session.ReadInt32Async(cancellationToken);
            var width = await session.ReadInt32Async(cancellationToken);
            var height = await session.ReadInt32Async(cancellationToken);
            if (protocol != ImageInspectionWorker.Protocol || width <= 0 || height <= 0)
            {
                throw new InvalidDataException("The image inspection worker returned invalid dimensions.");
            }

            session.Width = width;
            session.Height = height;
            return session;
        }
        catch
        {
            if (session is not null)
            {
                await session.DisposeAsync();
            }
            else
            {
                try
                {
                    if (process is not null && !process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                finally
                {
                    process?.Dispose();
                    if (cacheDirectory is not null)
                    {
                        DeleteCache(cacheDirectory);
                    }

                    WorkerSlot.Release();
                }
            }

            throw;
        }
    }

    public async Task<ImageInspectionFrame> ReadAsync(ImageInspectionRequest request, CancellationToken cancellationToken = default)
    {
        var expectedBytes = request.GetByteCount(Width, Height);
        await requests.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(disposed != 0, this);
            await SendAsync(request, cancellationToken);
            if (await ReadInt32Async(cancellationToken) != expectedBytes)
            {
                throw new InvalidDataException("The image inspection worker returned an invalid frame length.");
            }

            var pixels = new byte[expectedBytes];
            await process.StandardOutput.BaseStream.ReadExactlyAsync(pixels, cancellationToken);
            return new ImageInspectionFrame(request, pixels);
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
        finally
        {
            requests.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        monitorCancellation?.Cancel();
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            if (monitor is not null)
            {
                await monitor;
            }

            if (job is not null)
            {
                await job.StopAsync(cleanup.Token);
            }
            else if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            await process.WaitForExitAsync(cleanup.Token);
            await errorDrain.WaitAsync(cleanup.Token);
            DeleteCache(cacheDirectory);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception or OperationCanceledException)
        {
            AppLog.Current.Warning(nameof(ImageInspectionSession), $"Image inspection cleanup did not finish: {error.Message}");
        }
        finally
        {
            var diagnostics = errors.Format("Image inspection worker output:");
            if (diagnostics.Length > 0)
            {
                AppLog.Current.Warning(nameof(ImageInspectionSession), diagnostics);
            }

            job?.Dispose();
            process.Dispose();
            monitorCancellation?.Dispose();
            WorkerSlot.Release();
        }
    }

    private async Task WatchMemoryAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                process.Refresh();
                if (process.HasExited)
                {
                    return;
                }

                if (process.PrivateMemorySize64 > ImageInspectionWorker.MemoryLimitBytes)
                {
                    process.Kill(entireProcessTree: true);
                    return;
                }
            }
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                AppLog.Current.Warning(nameof(ImageInspectionSession), $"Image inspection memory monitor stopped: {error.Message}");
            }
        }
    }

    private async Task SendAsync<T>(T value, CancellationToken cancellationToken)
    {
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(value).AsMemory(), cancellationToken);
        await process.StandardInput.FlushAsync(cancellationToken);
    }

    private async Task<int> ReadInt32Async(CancellationToken cancellationToken)
    {
        var buffer = new byte[sizeof(int)];
        await process.StandardOutput.BaseStream.ReadExactlyAsync(buffer, cancellationToken);
        return BinaryPrimitives.ReadInt32LittleEndian(buffer);
    }

    private static ProcessStartInfo CreateStartInfo()
    {
        var assembly = typeof(Program).Assembly.Location;
        var executable = Path.ChangeExtension(assembly, OperatingSystem.IsWindows() ? ".exe" : string.Empty);
        var hasAppHost = File.Exists(executable);
        var startInfo = new ProcessStartInfo(hasAppHost ? executable : Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.Environment["MAGICK_MAP_LIMIT"] = "0";
        if (!hasAppHost)
        {
            startInfo.ArgumentList.Add(assembly);
        }

        startInfo.ArgumentList.Add(ImageInspectionWorker.Argument);
        return startInfo;
    }

    private static void DeleteCache(DirectoryInfo directory)
    {
        try
        {
            directory.Delete(recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Current.Warning(nameof(ImageInspectionSession), $"Could not remove the image inspection cache: {error.Message}");
        }
    }
}
