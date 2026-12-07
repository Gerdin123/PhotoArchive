using PhotoArchive.App.Diagnostics;
using System.ComponentModel;
using System.Diagnostics;
using PhotoArchive.Infrastructure.Manifest;
using PhotoArchive.Infrastructure;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.App.Review;

public abstract class ExternalPreprocessorRunnerBase : IPreprocessorRunner
{
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);
    private readonly IApplicationLogger logger;
    private readonly TimeSpan timeout;

    protected ExternalPreprocessorRunnerBase(IApplicationLogger logger, TimeSpan timeout)
    {
        this.logger = logger;
        this.timeout = timeout;
    }

    public abstract PreprocessorEngine Engine { get; }

    public abstract string DisplayName { get; }

    public void ValidateAvailable(PreprocessorRunRequest request)
    {
        _ = CreateStartInfo(request);
    }

    public async Task<PreprocessorRunResult> RunAsync(PreprocessorRunRequest request)
    {
        ApplicationStoragePaths.RequireOutsideInstallation(request.OutputRoot);
        ApplicationStoragePaths.RequireOutsideInstallation(request.DatabasePath);
        if (File.Exists(request.DatabasePath)) await new DatabaseUpgradeService().EnsureReadyAsync(request.DatabasePath, request.CancellationToken);
        await RunProcessAsync(request);
        request.CancellationToken.ThrowIfCancellationRequested();
        if (!request.Execute)
        {
            return new PreprocessorRunResult(request.DatabasePath, request.OutputRoot, 0, "Dry-run plan created.");
        }

        Report(request, "Importing", "Importing the completed preprocessing manifest...", 0, 0, 1);
        request.CancellationToken.ThrowIfCancellationRequested();
        var imported = await new PreprocessingManifestImporter().ImportAsync(
            request.ManifestPath, request.InputRoot, request.OutputRoot, request.DatabasePath, request.CancellationToken);
        Report(request, "Importing", "Preprocessing manifest imported.", imported.ArchiveFiles, 1, 1);
        return new PreprocessorRunResult(
            request.DatabasePath,
            request.OutputRoot,
            ImportedFiles: imported.ArchiveFiles,
            Message: $"Directory preprocessed and opened with {DisplayName}.");
    }

    private async Task RunProcessAsync(PreprocessorRunRequest request)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        Report(request, "Preparing", $"Starting {DisplayName}...", 0, 0, 1);
        var startInfo = CreateStartInfo(request);
        logger.Info(GetType().Name, $"Launching {DisplayName}: {FormatCommand(startInfo)}");
        using var timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(request.CancellationToken);
        timeoutCancellation.CancelAfter(timeout);
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Could not start {DisplayName}.");
        }

        using var job = WindowsChildProcessJob.TryAttach(process, logger);
        var standardOutput = new PreprocessorOutputTail(line => TryReportExternalProgress(line, request));
        var standardError = new PreprocessorOutputTail();
        Task? completion = null;
        try
        {
            Report(request, "Preparing", $"{DisplayName} started.", 1, 1, 1);
            completion = Task.WhenAll(
                standardOutput.ReadAsync(process.StandardOutput, timeoutCancellation.Token),
                standardError.ReadAsync(process.StandardError, timeoutCancellation.Token),
                process.WaitForExitAsync(timeoutCancellation.Token));
            await completion.WaitAsync(timeoutCancellation.Token);
        }
        catch (Exception failure)
        {
            var deadlineReached = timeoutCancellation.IsCancellationRequested;
            timeoutCancellation.Cancel();
            await StopProcessAsync(process, job, failure);
            if (completion is not null)
            {
                try
                {
                    await completion.WaitAsync(ShutdownTimeout);
                }
                catch (Exception error)
                {
                    if (!completion.IsCompleted)
                    {
                        logger.Warning(GetType().Name, $"The preprocessor output readers could not close promptly: {error.Message}");
                    }
                }
            }

            request.CancellationToken.ThrowIfCancellationRequested();
            if (failure is OperationCanceledException && deadlineReached)
            {
                throw new TimeoutException(
                    $"{DisplayName} did not finish within {timeout.TotalMinutes:0.##} minute(s). The preprocessing run was stopped so the setup can fail visibly."
                    + FormatDiagnostics(standardOutput, standardError), failure);
            }

            throw;
        }
        finally
        {
            var output = standardOutput.Format("Recent output:");
            var errors = standardError.Format("Recent errors:");
            if (output.Length > 0)
            {
                logger.Info(GetType().Name, $"{DisplayName} output:{output}");
            }

            if (errors.Length > 0)
            {
                logger.Warning(GetType().Name, $"{DisplayName} error output:{errors}");
            }
        }

        await StopProcessAsync(process, job);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"{DisplayName} failed with exit code {process.ExitCode}." + FormatDiagnostics(standardOutput, standardError));
        }
    }

    private async Task StopProcessAsync(Process process, WindowsChildProcessJob? job, Exception? runError = null)
    {
        using var shutdown = new CancellationTokenSource(ShutdownTimeout);
        try
        {
            if (job is not null)
            {
                await job.StopAsync(shutdown.Token);
            }
            else if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception error) when ((error is InvalidOperationException or Win32Exception) && process.HasExited)
                {
                }
            }

            await process.WaitForExitAsync(shutdown.Token);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or OperationCanceledException or NotSupportedException)
        {
            throw new PreprocessorShutdownException(
                $"Could not confirm that {DisplayName} and its child processes stopped. The archive may still be in use.",
                runError is null ? error : new AggregateException(runError, error));
        }
    }

    private static string FormatDiagnostics(PreprocessorOutputTail output, PreprocessorOutputTail errors) =>
        errors.Format("Recent errors:") + output.Format("Recent output:");

    protected abstract ProcessStartInfo CreateStartInfo(PreprocessorRunRequest request);

    protected static IReadOnlyList<string> BuildArguments(PreprocessorRunRequest request)
    {
        List<string> arguments = ["--input", request.InputRoot, "--output", request.OutputRoot, "--manifest", request.ManifestPath];
        if (request.Execute)
        {
            arguments.Add("--execute");
        }

        if (request.ApprovedManifestPath is not null)
        {
            arguments.AddRange(["--approved-plan", request.ApprovedManifestPath]);
        }

        if (request.PreviewReplacingOutput)
        {
            arguments.Add("--preview-replacing-output");
        }

        return arguments;
    }

    protected static ProcessStartInfo CreateStartInfo(string fileName, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    protected static string? FindRepositoryFile(string relativePath)
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, relativePath);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        return null;
    }

    private static void TryReportExternalProgress(string line, PreprocessorRunRequest request)
    {
        if (request.Progress is null || !line.StartsWith("PROGRESS|", StringComparison.Ordinal))
        {
            return;
        }

        var fields = SplitProgressLine(line);
        if (fields.Count != 5
            || !int.TryParse(fields[2], out var processed)
            || !int.TryParse(fields[3], out var total))
        {
            return;
        }

        request.Progress.Report(DirectorySetupProgress.Create(
            fields[1],
            fields[4],
            filesFound: total,
            filesProcessed: processed,
            totalFiles: total,
            request.ProgressStartedAtUtc));
    }

    private static IReadOnlyList<string> SplitProgressLine(string line)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        var escaped = false;
        foreach (var character in line)
        {
            if (escaped)
            {
                current.Append(character switch
                {
                    'r' => '\r',
                    'n' => '\n',
                    _ => character
                });
                escaped = false;
                continue;
            }

            if (character == '\\')
            {
                escaped = true;
                continue;
            }

            if (character == '|')
            {
                result.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(character);
        }

        result.Add(current.ToString());
        return result;
    }

    private static string FormatCommand(ProcessStartInfo startInfo)
    {
        var arguments = startInfo.ArgumentList.Count > 0
            ? string.Join(" ", startInfo.ArgumentList.Select(QuoteArgument))
            : startInfo.Arguments;
        return string.IsNullOrWhiteSpace(arguments)
            ? startInfo.FileName
            : $"{startInfo.FileName} {arguments}";
    }

    private static string QuoteArgument(string argument)
    {
        return argument.Any(char.IsWhiteSpace)
            ? $"\"{argument.Replace("\"", "\\\"", StringComparison.Ordinal)}\""
            : argument;
    }

    private static void Report(
        PreprocessorRunRequest request,
        string phase,
        string message,
        int filesFound,
        int filesProcessed,
        int? totalFiles)
    {
        request.Progress?.Report(DirectorySetupProgress.Create(
            phase,
            message,
            filesFound,
            filesProcessed,
            totalFiles,
            request.ProgressStartedAtUtc));
    }
}

internal sealed class PreprocessorShutdownException(string message, Exception innerException) : IOException(message, innerException);
