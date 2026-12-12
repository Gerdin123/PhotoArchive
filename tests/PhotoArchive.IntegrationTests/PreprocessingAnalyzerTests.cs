using PhotoArchive.Core.Preprocessing;
using PhotoArchive.Infrastructure;

namespace PhotoArchive.IntegrationTests;

public sealed class PreprocessingAnalyzerTests
{
    [Fact]
    public async Task Grouped_metadata_matches_single_file_reads_for_mixed_files()
    {
        var root = Directory.CreateTempSubdirectory("photoarchive-metadata-");
        try
        {
            var files = new List<ScannedFile>();
            for (var index = 0; index < 11; index++)
            {
                var name = $"bild 日本 {index}.jpg";
                var path = Path.Combine(root.FullName, name);
                if (index % 2 == 0)
                    File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "inspection-red.heic"), path);
                else
                    await File.WriteAllTextAsync(path, "invalid image");
                files.Add(new ScannedFile(path, name, ".jpg", new FileInfo(path).Length));
            }
            var reader = new ExifToolMetadataReader(new FileSystemMetadataReader());
            var expected = new List<DateInferenceEvidence>();
            foreach (var file in files)
                expected.Add(await reader.ReadDateEvidenceAsync(file));
            using var resources = new PreprocessingResources();
            var analyzed = await new PreprocessingAnalyzer().AnalyzeAsync(files, new SimpleFileClassifier(),
                new FileSystemHashService(), reader, new DateInferenceService(), resources);
            Assert.Equal(expected, analyzed.Select(file => file.DateEvidence));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Analysis_preserves_input_order_and_bounds_metadata_concurrency()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-analysis-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var files = new List<ScannedFile>();
            for (var index = 0; index < 40; index++)
            {
                var name = $"{index:D2}.txt";
                var path = Path.Combine(root, name);
                await File.WriteAllTextAsync(path, name);
                files.Add(new ScannedFile(path, name, ".txt", new FileInfo(path).Length));
            }
            var reader = new DelayedMetadataReader();
            using var resources = new PreprocessingResources();
            var progress = new List<int>();
            var results = await new PreprocessingAnalyzer().AnalyzeAsync(files, new SimpleFileClassifier(),
                new FileSystemHashService(), reader, new DateInferenceService(), resources, progress.Add);
            Assert.Equal(files.Select(file => file.FullPath), results.Select(file => file.ScannedFile.FullPath));
            Assert.Equal(files.Select(file => file.OriginalFileName), results.Select(file => file.DateEvidence.OriginalFileName));
            Assert.InRange(reader.Maximum, 1, Math.Min(4, resources.ProcessorLimit));
            Assert.Equal(0, reader.Active);
            Assert.Equal(files.Count, progress.Last());
            Assert.Equal(progress.Order(), progress);
            foreach (var result in results)
                Assert.Equal(await new FileSystemHashService().ComputeSha256Async(result.ScannedFile.FullPath), result.Sha256Hash);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Analysis_honors_cancellation_before_reporting_completion()
    {
        using var resources = new PreprocessingResources();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PreprocessingAnalyzer().AnalyzeAsync(
            [new ScannedFile("unused", "unused", ".txt", 0)], new SimpleFileClassifier(),
            new FileSystemHashService(), new DelayedMetadataReader(), new DateInferenceService(), resources,
            _ => Assert.Fail("Cancelled analysis reported completion."), cancellation.Token));
    }

    private sealed class DelayedMetadataReader : IMetadataReader
    {
        public int Active;
        public int Maximum;
        public async Task<DateInferenceEvidence> ReadDateEvidenceAsync(ScannedFile file, CancellationToken cancellationToken = default)
        {
            var active = Interlocked.Increment(ref Active);
            int previous;
            do { previous = Maximum; }
            while (active > previous && Interlocked.CompareExchange(ref Maximum, active, previous) != previous);
            try
            {
                await Task.Delay(file.OriginalFileName == "00.txt" ? 100 : 5, cancellationToken);
                return new DateInferenceEvidence(file.OriginalFileName);
            }
            finally
            {
                Interlocked.Decrement(ref Active);
            }
        }
    }
}
