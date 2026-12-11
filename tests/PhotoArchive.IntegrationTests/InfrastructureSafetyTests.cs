using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;
using PhotoArchive.Infrastructure;

namespace PhotoArchive.IntegrationTests;

public sealed class InfrastructureSafetyTests
{
    [Fact]
    public async Task FileSystemScanner_returns_recursive_files_in_stable_order()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "b"));
        Directory.CreateDirectory(Path.Combine(root, "a"));
        await File.WriteAllTextAsync(Path.Combine(root, "b", "two.txt"), "two");
        await File.WriteAllTextAsync(Path.Combine(root, "a", "one.txt"), "one");

        try
        {
            var files = new List<ScannedFile>();
            await foreach (var file in new FileSystemScanner().ScanAsync(root))
            {
                files.Add(file);
            }

            Assert.Equal(new[] { "one.txt", "two.txt" }, files.Select(file => file.OriginalFileName).ToArray());
            Assert.All(files, file => Assert.True(Path.IsPathFullyQualified(file.FullPath)));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("photo.jpg", new byte[] { 0xff, 0xd8, 0xff, 0x00 }, MediaKind.SupportedImage, "signature")]
    [InlineData("photo.png", new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }, MediaKind.SupportedImage, "signature")]
    [InlineData("photo.gif", new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61 }, MediaKind.SupportedImage, "signature")]
    [InlineData("photo.tif", new byte[] { 0x49, 0x49, 0x2a, 0x00 }, MediaKind.SupportedImage, "signature")]
    [InlineData("photo.tiff", new byte[] { 0x4d, 0x4d, 0x00, 0x2a }, MediaKind.SupportedImage, "signature")]
    [InlineData("photo.webp", new byte[] { 0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50 }, MediaKind.SupportedImage, "signature")]
    [InlineData("clip.mp4", new byte[] { 0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6f, 0x6d }, MediaKind.SupportedVideo, "video extension and signature")]
    [InlineData("clip.avi", new byte[] { 0x52, 0x49, 0x46, 0x46, 0x24, 0x08, 0x00, 0x00, 0x41, 0x56, 0x49, 0x20 }, MediaKind.SupportedVideo, "video extension and signature")]
    [InlineData("notes.txt", new byte[] { 0x01, 0x02 }, MediaKind.Unsupported, "Unsupported extension")]
    public async Task SimpleFileClassifier_classifies_supported_signatures_and_unsupported_extensions(
        string fileName,
        byte[] bytes,
        MediaKind expectedKind,
        string expectedReasonFragment)
    {
        var path = Path.Combine(Path.GetTempPath(), $"photoarchive-classify-{Guid.NewGuid():N}-{fileName}");
        await File.WriteAllBytesAsync(path, bytes);

        try
        {
            var scanned = new ScannedFile(path, fileName, Path.GetExtension(fileName), bytes.Length);

            var result = await new SimpleFileClassifier().ClassifyAsync(scanned);

            Assert.Equal(expectedKind, result.MediaKind);
            Assert.Contains(expectedReasonFragment, result.Reason, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SimpleFileClassifier_keeps_supported_extension_when_signature_is_unknown()
    {
        var path = Path.Combine(Path.GetTempPath(), $"photoarchive-classify-{Guid.NewGuid():N}.jpg");
        await File.WriteAllTextAsync(path, "not a real jpeg");

        try
        {
            var result = await new SimpleFileClassifier().ClassifyAsync(new ScannedFile(path, Path.GetFileName(path), ".jpg", 15));

            Assert.Equal(MediaKind.SupportedImage, result.MediaKind);
            Assert.Contains("signature not recognized", result.Reason, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OutputPlanValidator_rejects_output_inside_input_and_existing_destinations()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-validate-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(input, "cleaned");
        Directory.CreateDirectory(output);
        var source = Path.Combine(input, "photo.jpg");
        var destination = Path.Combine(output, "Photos", "2010-2019", "2010", "20100102 - 1.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllTextAsync(source, "source");
        await File.WriteAllTextAsync(destination, "already exists");

        try
        {
            var plan = new OutputPlan(
                new PreprocessingSettings(input, output, Execute: true),
                DateTimeOffset.UtcNow,
                new[]
                {
                    new PlannedFileOperation(
                        source,
                        destination,
                        MediaKind.SupportedImage,
                        "hash",
                        new DateTimeOffset(2010, 1, 2, 0, 0, 0, TimeSpan.Zero),
                        DateConfidence.High,
                        "EXIF:DateTimeOriginal",
                        IsDuplicate: false,
                        CanonicalSourcePath: null,
                        DuplicateGroupId: null)
                });

            var errors = new OutputPlanValidator().Validate(plan);

            Assert.Contains(errors, error => error.Contains("Output path cannot be inside input path", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(errors, error => error.Contains("Destination already exists", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task OutputPlanValidator_allows_output_inside_input_when_explicitly_configured()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-validate-allow-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(input, "cleaned");
        Directory.CreateDirectory(output);
        var source = Path.Combine(input, "photo.jpg");
        await File.WriteAllTextAsync(source, "source");

        try
        {
            var plan = new OutputPlan(
                new PreprocessingSettings(input, output, Execute: true, AllowOutputInsideInput: true),
                DateTimeOffset.UtcNow,
                new[]
                {
                    new PlannedFileOperation(
                        source,
                        Path.Combine(output, "photo.jpg"),
                        MediaKind.Unsupported,
                        "hash",
                        null,
                        DateConfidence.Unknown,
                        "Unknown",
                        IsDuplicate: false,
                        CanonicalSourcePath: null,
                        DuplicateGroupId: null)
                });

            var errors = new OutputPlanValidator().Validate(plan);

            Assert.DoesNotContain(errors, error => error.Contains("Output path cannot be inside input path", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void OutputPlanValidator_reports_missing_source_files_without_throwing()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-validate-missing-source-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var missingSource = Path.Combine(input, "missing.jpg");
        Directory.CreateDirectory(input);

        try
        {
            var plan = new OutputPlan(
                new PreprocessingSettings(input, output, Execute: true),
                DateTimeOffset.UtcNow,
                new[]
                {
                    new PlannedFileOperation(
                        missingSource,
                        Path.Combine(output, "Photos", "UnknownDate", "UnknownDate - hash.jpg"),
                        MediaKind.SupportedImage,
                        "hash",
                        null,
                        DateConfidence.Unknown,
                        "Unknown",
                        IsDuplicate: false,
                        CanonicalSourcePath: null,
                        DuplicateGroupId: null)
                });

            var errors = new OutputPlanValidator().Validate(plan);

            Assert.Contains(errors, error => error.Contains("source", StringComparison.OrdinalIgnoreCase)
                && error.Contains("missing", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ArchiveExecutor_does_not_overwrite_existing_destination()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-exec-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "source.jpg");
        var destination = Path.Combine(root, "destination.jpg");
        await File.WriteAllTextAsync(source, "source");
        await File.WriteAllTextAsync(destination, "existing");

        try
        {
            var sourceHash = await new FileSystemHashService().ComputeSha256Async(source);
            var plan = new OutputPlan(
                new PreprocessingSettings(root, Path.Combine(root, "out"), Execute: true),
                DateTimeOffset.UtcNow,
                new[]
                {
                    new PlannedFileOperation(
                        source,
                        destination,
                        MediaKind.SupportedImage,
                        sourceHash,
                        null,
                        DateConfidence.Unknown,
                        "Unknown",
                        IsDuplicate: false,
                        CanonicalSourcePath: null,
                        DuplicateGroupId: null)
                });

            var result = Assert.Single(await new ArchiveExecutor(new FileSystemHashService()).ExecuteAsync(plan));

            Assert.Equal("Failed", result.ExecutionResult);
            Assert.Equal("Destination already exists.", result.ErrorMessage);
            Assert.Equal("existing", await File.ReadAllTextAsync(destination));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ArchiveExecutor_records_missing_source_failure_and_continues_with_later_operations()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-exec-missing-source-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var missingSource = Path.Combine(root, "missing.jpg");
        var existingSource = Path.Combine(root, "existing.jpg");
        var firstDestination = Path.Combine(root, "out", "missing.jpg");
        var secondDestination = Path.Combine(root, "out", "existing.jpg");
        await File.WriteAllTextAsync(existingSource, "existing");

        try
        {
            var existingHash = await new FileSystemHashService().ComputeSha256Async(existingSource);
            var plan = new OutputPlan(
                new PreprocessingSettings(root, Path.Combine(root, "out"), Execute: true),
                DateTimeOffset.UtcNow,
                new[]
                {
                    new PlannedFileOperation(
                        missingSource,
                        firstDestination,
                        MediaKind.SupportedImage,
                        "missing-hash",
                        null,
                        DateConfidence.Unknown,
                        "Unknown",
                        IsDuplicate: false,
                        CanonicalSourcePath: null,
                        DuplicateGroupId: null),
                    new PlannedFileOperation(
                        existingSource,
                        secondDestination,
                        MediaKind.SupportedImage,
                        existingHash,
                        null,
                        DateConfidence.Unknown,
                        "Unknown",
                        IsDuplicate: false,
                        CanonicalSourcePath: null,
                        DuplicateGroupId: null)
                });

            var results = await new ArchiveExecutor(new FileSystemHashService()).ExecuteAsync(plan);

            Assert.Equal(2, results.Count);
            Assert.Equal("Failed", results[0].ExecutionResult);
            Assert.Contains("not find", results[0].ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Copied", results[1].ExecutionResult);
            Assert.True(File.Exists(secondDestination));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ArchiveExecutor_reports_progress_for_each_failed_and_successful_operation()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-exec-progress-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var missingSource = Path.Combine(root, "missing.jpg");
        var existingSource = Path.Combine(root, "existing.jpg");
        await File.WriteAllTextAsync(existingSource, "existing");
        var existingHash = await new FileSystemHashService().ComputeSha256Async(existingSource);
        var reports = new List<ArchiveExecutionProgress>();

        try
        {
            var plan = new OutputPlan(
                new PreprocessingSettings(root, Path.Combine(root, "out"), Execute: true),
                DateTimeOffset.UtcNow,
                new[]
                {
                    new PlannedFileOperation(
                        missingSource,
                        Path.Combine(root, "out", "missing.jpg"),
                        MediaKind.SupportedImage,
                        "missing-hash",
                        null,
                        DateConfidence.Unknown,
                        "Unknown",
                        IsDuplicate: false,
                        CanonicalSourcePath: null,
                        DuplicateGroupId: null),
                    new PlannedFileOperation(
                        existingSource,
                        Path.Combine(root, "out", "existing.jpg"),
                        MediaKind.SupportedImage,
                        existingHash,
                        null,
                        DateConfidence.Unknown,
                        "Unknown",
                        IsDuplicate: false,
                        CanonicalSourcePath: null,
                        DuplicateGroupId: null)
                });

            await new ArchiveExecutor(new FileSystemHashService()).ExecuteAsync(plan, reports.Add);

            Assert.Equal(new[] { 1, 2 }, reports.Select(report => report.CompletedOperations).ToArray());
            Assert.All(reports, report => Assert.Equal(2, report.TotalOperations));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Parallel_archive_executor_waits_for_active_verification_and_preserves_order_on_cancellation()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-parallel-exec-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var output = Path.Combine(root, "output");
        var operations = new List<PlannedFileOperation>();
        var hashes = new FileSystemHashService();
        using var cancellation = new CancellationTokenSource();
        var gate = new GatedHashService(hashes);
        try
        {
            for (var index = 0; index < 3; index++)
            {
                var name = $"file-{index}.txt";
                var source = Path.Combine(root, name);
                await File.WriteAllTextAsync(source, name);
                operations.Add(new PlannedFileOperation(
                    source, Path.Combine(output, name), MediaKind.Unsupported,
                    await hashes.ComputeSha256Async(source), null, DateConfidence.Unknown, "Unknown",
                    IsDuplicate: false, CanonicalSourcePath: null, DuplicateGroupId: null));
            }

            var plan = new OutputPlan(new PreprocessingSettings(root, output, Execute: true), DateTimeOffset.UtcNow, operations);
            var executing = new ArchiveExecutor(gate).ExecuteValidatedPlanAsync(plan, 2, null, cancellation.Token);
            try
            {
                await gate.BothStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await cancellation.CancelAsync();
                Assert.False(executing.IsCompleted);
            }
            finally
            {
                gate.Release.TrySetResult();
                await executing;
            }

            var results = await executing;
            Assert.Equal(operations.Select(operation => operation.SourcePath), results.Select(operation => operation.SourcePath));
            Assert.Equal(new[] { "Copied", "Copied", "Planned" }, results.Select(operation => operation.ExecutionResult));
            foreach (var result in results.Take(2))
            {
                Assert.Equal(result.Sha256Hash, await hashes.ComputeSha256Async(result.DestinationPath));
                Assert.Equal(result.Sha256Hash, await hashes.ComputeSha256Async(result.SourcePath));
            }

            Assert.False(File.Exists(results[2].DestinationPath));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class GatedHashService(IHashService hashes) : IHashService
    {
        private int started;
        public TaskCompletionSource BothStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref started) == 2)
            {
                BothStarted.TrySetResult();
            }

            await Release.Task.WaitAsync(cancellationToken);
            return await hashes.ComputeSha256Async(filePath, cancellationToken);
        }
    }

    [Fact]
    public async Task ArchiveExecutor_reports_hash_mismatch_after_copy()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-exec-hash-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "source.jpg");
        var destination = Path.Combine(root, "out", "destination.jpg");
        await File.WriteAllTextAsync(source, "source");

        try
        {
            var plan = new OutputPlan(
                new PreprocessingSettings(root, Path.Combine(root, "out"), Execute: true),
                DateTimeOffset.UtcNow,
                new[]
                {
                    new PlannedFileOperation(
                        source,
                        destination,
                        MediaKind.SupportedImage,
                        "not-the-real-hash",
                        null,
                        DateConfidence.Unknown,
                        "Unknown",
                        IsDuplicate: false,
                        CanonicalSourcePath: null,
                        DuplicateGroupId: null)
                });

            var result = Assert.Single(await new ArchiveExecutor(new FileSystemHashService()).ExecuteAsync(plan));

            Assert.Equal("Failed", result.ExecutionResult);
            Assert.Equal("Copied file hash did not match source hash.", result.ErrorMessage);
            Assert.True(File.Exists(destination));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
