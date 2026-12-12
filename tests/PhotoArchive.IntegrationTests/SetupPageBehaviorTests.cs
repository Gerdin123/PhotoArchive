using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Persistence;
using PhotoArchive.App.Review;

namespace PhotoArchive.IntegrationTests;

public sealed class SetupPageBehaviorTests
{
    [Theory]
    [InlineData(PreprocessorEngine.RustCli)]
    [InlineData(PreprocessorEngine.RustGrouped)]
    [InlineData(PreprocessorEngine.RustQueued)]
    public async Task Rust_start_completes_without_waiting_for_preview(PreprocessorEngine engine)
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-direct-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var database = Path.Combine(root, "archive.db");
        Directory.CreateDirectory(input);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(input, "original.txt"), "preserve");
            var model = new SetupPageViewModel(database, new DirectorySetupSettingsStore(Path.Combine(root, "settings.json")));
            model.ApplyManualSelection(input, output, database, false, engine);
            await model.OpenOrPreprocessWithUiStateAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(1, model.CompletedResult?.FileCount);
            Assert.Single(Directory.GetFiles(Path.Combine(output, "Manifests"), "preprocessing-*.json"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Checking_the_archive_identifies_empty_valid_populated_and_unreadable_databases()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-check-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "original");
        var output = Path.Combine(root, "cleaned");
        var database = Path.Combine(root, "archive.db");
        Directory.CreateDirectory(input);
        try
        {
            var model = new SetupPageViewModel(database, new DirectorySetupSettingsStore(Path.Combine(root, "settings.json")));
            model.ApplyManualSelection(input, output, database, false, PreprocessorEngine.CSharpInProcess);
            Assert.Equal("Check archive", model.StartAction);
            await CheckAsync();
            Assert.Equal("Preview copy", model.StartAction);
            Assert.False(File.Exists(database));

            await using (var context = PhotoArchiveDbContextFactory.Create(database))
            {
                await context.Database.MigrateAsync();
                context.ArchiveFiles.Add(new ArchiveFile
                {
                    OriginalPath = Path.Combine(input, "photo.jpg"), OriginalFileName = "photo.jpg",
                    Extension = ".jpg", MediaKind = MediaKind.SupportedImage
                });
                await context.SaveChangesAsync();
            }
            var unreadableDatabase = Path.Combine(root, "bad.db");
            model.DatabasePath = unreadableDatabase;
            await File.WriteAllTextAsync(unreadableDatabase, "invalid SQLite fixture");
            await CheckAsync();
            Assert.Contains("could not be read", model.CheckError);

            model.DatabasePath = database;
            await CheckAsync();
            Assert.Equal("Open archive", model.StartAction);
            model.OutputRoot = Path.Combine(input, "nested");
            await CheckAsync();
            Assert.True(model.HasOutputPathError);
            Assert.Equal("Check archive", model.StartAction);

            async Task CheckAsync()
            {
                model.StartCommand.Execute(null);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (!model.StartCommand.CanExecute(null)) await Task.Delay(20, timeout.Token);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Setup_cancellation_returns_to_selection_without_copying_or_importing()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-cancel-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var database = Path.Combine(root, "archive.db");
        var source = Path.Combine(input, "20070414.txt");
        Directory.CreateDirectory(input);
        await File.WriteAllTextAsync(source, "fixture");
        try
        {
            var store = new DirectorySetupSettingsStore(Path.Combine(root, "settings.json"));
            store.Save(new DirectorySetupSettings(null, null, null, ExternalPreprocessorTimeoutMinutes: 12));
            var viewModel = new SetupPageViewModel(database, store);
            viewModel.ApplyManualSelection(input, output, database, forceClean: false, PreprocessorEngine.CSharpInProcess);
            var previewReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            viewModel.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(viewModel.IsPlanApprovalVisible) && viewModel.IsPlanApprovalVisible)
                {
                    previewReady.TrySetResult();
                }
            };
            var run = viewModel.OpenOrPreprocessWithUiStateAsync();
            await previewReady.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(viewModel.CanCancelPreprocessing);

            viewModel.CancelPreprocessingCommand.Execute(null);
            await run.WaitAsync(TimeSpan.FromSeconds(15));

            Assert.False(viewModel.CanCancelPreprocessing);
            Assert.False(viewModel.IsPlanApprovalVisible);
            Assert.True(viewModel.IsSelectionVisible);
            Assert.False(viewModel.IsErrorVisible);
            Assert.Null(viewModel.CompletedResult);
            Assert.False(File.Exists(database));
            Assert.False(Directory.Exists(Path.Combine(output, "Unsupported")));
            Assert.Equal("fixture", await File.ReadAllTextAsync(source));
            Assert.Equal(12, store.Load().ExternalPreprocessorTimeoutMinutes);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SetupPageViewModel_preprocesses_directory_and_populates_summary_metrics()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-summary-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "IMG_20100102.jpg"), [0xff, 0xd8, 0xff, 0x01]);
        await File.WriteAllBytesAsync(Path.Combine(input, "VID_20100102.mp4"), MinimalMp4Header());
        var expectedBytes = Directory.EnumerateFiles(input).Sum(path => new FileInfo(path).Length);
        var statuses = new List<string>();

        try
        {
            var viewModel = new SetupPageViewModel(
                databasePath,
                new DirectorySetupSettingsStore(Path.Combine(root, "settings.json")),
                openedAsync: _ => Task.CompletedTask,
                setStatus: statuses.Add);
            viewModel.ApplyManualSelection(input, output, databasePath, forceClean: false, PreprocessorEngine.CSharpInProcess);

            var previewReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            viewModel.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(viewModel.IsPlanApprovalVisible) && viewModel.IsPlanApprovalVisible)
                {
                    previewReady.TrySetResult();
                }
            };
            var wallTime = System.Diagnostics.Stopwatch.StartNew();
            var run = viewModel.OpenOrPreprocessWithUiStateAsync();
            await previewReady.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(run.IsCompleted);
            Assert.Equal(2, viewModel.PlanFiles!.Count);
            Assert.False(File.Exists(databasePath));
            Assert.False(Directory.Exists(Path.Combine(output, "Photos")));
            var elapsed = viewModel.ElapsedText;
            var eta = viewModel.EtaText;
            var waiting = System.Diagnostics.Stopwatch.StartNew();
            await Task.Delay(TimeSpan.FromSeconds(1));
            Assert.Equal(elapsed, viewModel.ElapsedText);
            Assert.Equal(eta, viewModel.EtaText);
            waiting.Stop();
            var approvedPercentage = viewModel.CurrentPercentage;
            var afterApproval = new List<double>();
            viewModel.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(viewModel.CurrentPercentage))
                    afterApproval.Add(viewModel.CurrentPercentage);
            };
            viewModel.ApprovePlanCommand.Execute(null);
            await run.WaitAsync(TimeSpan.FromSeconds(15));

            Assert.True(viewModel.IsSummaryVisible);
            Assert.False(viewModel.IsErrorVisible);
            Assert.NotNull(viewModel.CompletedResult);
            Assert.True(wallTime.Elapsed - viewModel.CompletedResult.Elapsed >= waiting.Elapsed - TimeSpan.FromMilliseconds(100),
                "The completion duration should exclude the approval wait.");
            Assert.NotEmpty(afterApproval);
            Assert.All(afterApproval, percentage => Assert.True(percentage >= approvedPercentage));
            Assert.Equal("2", viewModel.SummaryTotalFiles);
            Assert.Equal("1", viewModel.SummaryImages);
            Assert.Equal("1", viewModel.SummaryVideos);
            Assert.Equal("0", viewModel.SummaryDuplicateCount);
            Assert.Equal("0", viewModel.SummaryUnsupportedCount);
            Assert.Equal(FormatBytes(expectedBytes), viewModel.SummaryTotalBytes);
            Assert.Equal(output, viewModel.SummaryOutputFolderPath);
            Assert.Equal(databasePath, viewModel.SummaryDatabasePathValue);
            Assert.All(viewModel.ProgressItems, item => Assert.True(item.IsDone));
            Assert.Contains(statuses, status => status.Contains("Complete:", StringComparison.Ordinal));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static byte[] MinimalMp4Header()
    {
        return
        [
            0x00, 0x00, 0x00, 0x18,
            0x66, 0x74, 0x79, 0x70,
            0x69, 0x73, 0x6f, 0x6d,
            0x00, 0x00, 0x02, 0x00,
            0x69, 0x73, 0x6f, 0x6d,
            0x69, 0x73, 0x6f, 0x32
        ];
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var size = (double)Math.Max(0, bytes);
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{size:0} {units[unit]}" : $"{size:0.#} {units[unit]}";
    }
}
