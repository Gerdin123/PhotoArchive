using PhotoArchive.Core.Preprocessing;

namespace PhotoArchive.Infrastructure;

public sealed class PreprocessingAnalyzer
{
    public async Task<AnalyzedFile[]> AnalyzeAsync(
        IReadOnlyList<ScannedFile> files,
        IFileClassifier classifier,
        IHashService hashService,
        IMetadataReader metadataReader,
        IDateInferenceService dateInference,
        PreprocessingResources resources,
        Action<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var metadataSlots = new SemaphoreSlim(Math.Clamp(resources.ProcessorLimit, 1, 4));
        var results = new AnalyzedFile[files.Count];
        for (var start = 0; start < files.Count;)
        {
            var workers = resources.Workers();
            var count = Math.Min(Math.Max(32, workers * 2), files.Count - start);
            await Parallel.ForEachAsync(
                Enumerable.Range(start, count),
                new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = cancellationToken },
                async (index, token) =>
                {
                    var file = files[index];
                    var classification = await classifier.ClassifyAsync(file, token);
                    var hash = await hashService.ComputeSha256Async(file.FullPath, token);
                    await metadataSlots.WaitAsync(token);
                    DateInferenceEvidence evidence;
                    try
                    {
                        evidence = await metadataReader.ReadDateEvidenceAsync(file, token);
                    }
                    finally
                    {
                        metadataSlots.Release();
                    }
                    results[index] = new AnalyzedFile(file, classification.MediaKind, hash, evidence, dateInference.Infer(evidence));
                });
            start += count;
            progress?.Invoke(start);
        }
        return results;
    }
}
