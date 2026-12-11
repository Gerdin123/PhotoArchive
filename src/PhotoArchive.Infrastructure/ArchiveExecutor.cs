using PhotoArchive.Core.Preprocessing;

namespace PhotoArchive.Infrastructure;

public sealed class ArchiveExecutor : IArchiveExecutor
{
    private readonly IHashService hashService;

    public ArchiveExecutor(IHashService hashService)
    {
        this.hashService = hashService;
    }

    public async Task<IReadOnlyList<PlannedFileOperation>> ExecuteAsync(
        OutputPlan plan,
        CancellationToken cancellationToken = default)
    {
        return await ExecuteAsync(plan, progress: null, cancellationToken);
    }

    public async Task<IReadOnlyList<PlannedFileOperation>> ExecuteAsync(
        OutputPlan plan,
        Action<ArchiveExecutionProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        var results = new List<PlannedFileOperation>(plan.Operations.Count);
        var completed = 0;

        foreach (var operation in plan.Operations)
        {
            cancellationToken.ThrowIfCancellationRequested();

            results.Add(await CopyAsync(operation, cancellationToken));

            completed++;
            progress?.Invoke(new ArchiveExecutionProgress(completed, plan.Operations.Count));
        }

        return results;
    }
    // Only the app uses this with a validated plan. Started copies finish verification before
    // cancellation returns so that the caller can persist the outcome of every file it touched.
    public async Task<IReadOnlyList<PlannedFileOperation>> ExecuteValidatedPlanAsync(
        OutputPlan plan,
        int maxConcurrency,
        Action<ArchiveExecutionProgress>? progress,
        CancellationToken cancellationToken)
    {
        var results = plan.Operations.ToArray();
        var completed = 0;
        var progressLock = new object();
        try
        {
            await Parallel.ForEachAsync(
                Enumerable.Range(0, results.Length),
                new ParallelOptions { MaxDegreeOfParallelism = maxConcurrency, CancellationToken = cancellationToken },
                async (index, token) =>
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    results[index] = await CopyAsync(plan.Operations[index], CancellationToken.None);
                    lock (progressLock)
                    {
                        completed++;
                        if (completed % 32 == 0 || completed == results.Length)
                        {
                            progress?.Invoke(new ArchiveExecutionProgress(completed, results.Length));
                        }
                    }
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Unstarted operations retain their original Planned result.
        }

        return results;
    }

    private async Task<PlannedFileOperation> CopyAsync(PlannedFileOperation operation, CancellationToken cancellationToken)
    {
        try
        {
            if (File.Exists(operation.DestinationPath))
            {
                return operation with { ExecutionResult = "Failed", ErrorMessage = "Destination already exists." };
            }

            var destinationDirectory = Path.GetDirectoryName(operation.DestinationPath);
            if (!string.IsNullOrWhiteSpace(destinationDirectory))
            {
                Directory.CreateDirectory(destinationDirectory);
            }

            File.Copy(operation.SourcePath, operation.DestinationPath, overwrite: false);
            var copiedHash = await hashService.ComputeSha256Async(operation.DestinationPath, cancellationToken);
            return copiedHash.Equals(operation.Sha256Hash, StringComparison.OrdinalIgnoreCase)
                ? operation with { ExecutionResult = "Copied" }
                : operation with { ExecutionResult = "Failed", ErrorMessage = "Copied file hash did not match source hash." };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return operation with { ExecutionResult = "Failed", ErrorMessage = ex.Message };
        }
    }
}

public sealed record ArchiveExecutionProgress(
    int CompletedOperations,
    int TotalOperations);
