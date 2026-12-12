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
        const int groupSize = 8;
        var results = new AnalyzedFile[files.Count];
        var completed = 0;
        var progressLock = new object();
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(resources.Workers(), 1, 4),
            CancellationToken = cancellationToken
        };
        // Workers pull the next group immediately. Each owns a disjoint range in the plan.
        await Parallel.ForEachAsync(Enumerable.Range(0, (files.Count + groupSize - 1) / groupSize), options,
            async (groupIndex, token) =>
            {
                var start = groupIndex * groupSize;
                var group = new ScannedFile[Math.Min(groupSize, files.Count - start)];
                var classifications = new MediaClassification[group.Length];
                var hashes = new string[group.Length];
                for (var i = 0; i < group.Length; i++)
                {
                    var file = group[i] = files[start + i];
                    classifications[i] = await classifier.ClassifyAsync(file, token);
                    hashes[i] = await hashService.ComputeSha256Async(file.FullPath, token);
                }

                var evidence = metadataReader is ExifToolMetadataReader exif
                    ? await exif.ReadGroupAsync(group, token)
                    : null;
                for (var i = 0; i < group.Length; i++)
                {
                    var dates = evidence?[i] ?? await metadataReader.ReadDateEvidenceAsync(group[i], token);
                    results[start + i] = new AnalyzedFile(group[i], classifications[i].MediaKind, hashes[i], dates, dateInference.Infer(dates));
                }
                lock (progressLock)
                {
                    completed += group.Length;
                    progress?.Invoke(completed);
                }
            });
        return results;
    }
}
