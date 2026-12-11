using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Persistence;
using SkiaSharp;

namespace PhotoArchive.IntegrationTests;

[Collection("Avalonia GUI")]
public sealed class HomePerformanceTests
{
    [AvaloniaFact]
    [Trait("Category", "Performance")]
    public async Task Home_50000_file_filter_sort_and_page_p95_meet_250ms_after_opening()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-home-benchmark-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var database = Path.Combine(root, "archive.db");
        var thumbnail = Path.Combine(root, "thumbnail.jpg");
        using (var bitmap = new SKBitmap(320, 240))
        {
            bitmap.Erase(SKColors.CadetBlue);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 85);
            await File.WriteAllBytesAsync(thumbnail, data.ToArray());
        }
        Window? window = null;
        try
        {
            await SeedAsync(database, thumbnail);
            var appearance = new ApplicationSettingsViewModel(new DirectorySetupSettingsStore(Path.Combine(root, "settings.json")));
            var home = new HomePage(new PhotoReviewRepository(database), _ => { }, _ => { }, _ => Task.CompletedTask, appearance);
            var model = Assert.IsType<HomePageViewModel>(home.DataContext);
            window = new Window { Width = 1280, Height = 1000, Content = home };
            window.Show();
            await home.InitializeAsync();
            Assert.Equal("50000", (await CountAllAsync(database)).ToString(CultureInfo.InvariantCulture));
            var results = new List<LatencyResult>();
            var path = Path.Combine(RepositoryRoot(), "reports", "benchmarks", "home", "latest.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Delete(path);
            foreach (var category in new[] { "filter", "sort", "page" })
            {
                using var commands = new CommandTimings();
                await model.ResetFiltersAsync();
                async Task<(double Action, double Render)> ExerciseAsync(int index)
                {
                    var action = Stopwatch.StartNew();
                    if (category == "filter")
                    {
                        model.SearchText = index % 3 == 1 ? "photo-01" : null;
                        model.FromDateText = index % 3 == 2 ? "2020-01-01" : null;
                        model.ThroughDateText = index % 3 == 2 ? "2020-12-31" : null;
                        await model.ApplyFiltersAsync();
                    }
                    else if (category == "sort")
                    {
                        model.SelectedSortModeOption = model.SortOptions[index % model.SortOptions.Count];
                        await model.ApplyFiltersAsync();
                    }
                    else if (index % 5 == 0) await model.NextPageAsync();
                    else if (index % 5 == 1) await model.PreviousPageAsync();
                    else if (index % 5 == 2) await model.LastPageAsync();
                    else if (index % 5 == 3) await model.FirstPageAsync();
                    else
                    {
                        typeof(HomePageViewModel).GetProperty(nameof(HomePageViewModel.PageNumber))!.SetValue(model, model.TotalPages / 2);
                        await model.NextPageAsync();
                    }
                    action.Stop();
                    var render = Stopwatch.StartNew();
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    using var frame = window.CaptureRenderedFrame(); // Include binding/layout and Skia gallery rendering.
                    Assert.NotNull(frame);
                    Assert.InRange(model.PhotoItems.Count, 1, 24);
                    render.Stop();
                    return (action.Elapsed.TotalMilliseconds, render.Elapsed.TotalMilliseconds);
                }
                for (var warmup = 0; warmup < 5; warmup++) await ExerciseAsync(warmup);
                var samples = new List<double>();
                var actionSamples = new List<double>();
                var renderSamples = new List<double>();
                var sqlSamples = new List<double>();
                for (var sample = 0; sample < 25; sample++)
                {
                    var timer = Stopwatch.StartNew();
                    commands.Reset();
                    var phases = await ExerciseAsync(sample);
                    timer.Stop();
                    samples.Add(timer.Elapsed.TotalMilliseconds);
                    actionSamples.Add(phases.Action); renderSamples.Add(phases.Render);
                    sqlSamples.Add(commands.TotalMilliseconds);
                }
                var ordered = samples.Order().ToArray();
                results.Add(new(category, ordered[(int)Math.Ceiling(ordered.Length * 0.95) - 1], ordered[ordered.Length / 2], ordered[^1], samples,
                    actionSamples.Order().ElementAt(23), renderSamples.Order().ElementAt(23), sqlSamples.Order().ElementAt(23), commands.ByKind));
                var report = new { ArchiveFiles = 50000, SamplesPerCategory = 25, WarmupsPerCategory = 5, TargetP95Milliseconds = 250,
                    Runtime = RuntimeInformation.FrameworkDescription, Architecture = RuntimeInformation.ProcessArchitecture.ToString(), ProcessorCount = Environment.ProcessorCount,
                    Configuration = BuildConfiguration, Measurement = "Awaited Home action plus dispatcher, layout, and rendered 1280x1000 gallery frame; archive opening excluded", Results = results };
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            }
            Assert.True(results.All(result => result.P95Milliseconds <= 250),
                string.Join("; ", results.Select(result => $"{result.Category} p95={result.P95Milliseconds:F1} ms (median {result.MedianMilliseconds:F1}, max {result.MaximumMilliseconds:F1})")));
        }
        finally
        {
            window?.Close();
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, true);
        }
    }

    private static async Task SeedAsync(string database, string thumbnail)
    {
        await using var context = PhotoArchiveDbContextFactory.Create(database);
        await context.Database.MigrateAsync();
        await context.Database.OpenConnectionAsync();
        var connection = (SqliteConnection)context.Database.GetDbConnection();
        await using var transaction = connection.BeginTransaction();
        using var files = connection.CreateCommand(); files.Transaction = transaction;
        files.CommandText = "INSERT INTO ArchiveFiles (Id,OriginalPath,CurrentPath,OriginalFileName,Extension,FileSizeBytes,Sha256Hash,MediaKind,Status,CreatedAtUtc,UpdatedAtUtc,ThumbnailPath,ThumbnailStatus) VALUES ($id,$path,$current,$name,$extension,2000000,$hash,$kind,$status,'2020-01-01 00:00:00+00:00','2020-01-01 00:00:00+00:00',$thumbnail,'Generated')";
        foreach (var name in new[] { "$id", "$path", "$current", "$name", "$extension", "$hash", "$kind", "$status", "$thumbnail" }) files.Parameters.AddWithValue(name, string.Empty);
        using var metadata = connection.CreateCommand(); metadata.Transaction = transaction;
        metadata.CommandText = "INSERT INTO PhotoMetadata (ArchiveFileId,InferredTakenDate,TakenDateUtcTicks,DateConfidence,CameraMake,CameraModel,Width,Height,Title,AverageColorHex,PerceptualHash) VALUES ($id,$date,$ticks,$confidence,'Fixture','Camera',6000,4000,$title,'52829D','0001020304050607')";
        foreach (var name in new[] { "$id", "$date", "$ticks", "$confidence", "$title" }) metadata.Parameters.AddWithValue(name, string.Empty);
        using var links = connection.CreateCommand(); links.Transaction = transaction;
        links.CommandText = "INSERT INTO PhotoTags (ArchiveFileId,TagId) VALUES ($id,$tag)";
        links.Parameters.AddWithValue("$id", string.Empty); links.Parameters.AddWithValue("$tag", string.Empty);
        var random = new Random(1729);
        var identity = new byte[16];
        Guid NextId() { random.NextBytes(identity); return new Guid(identity); }
        var tag = NextId();
        using (var tags = connection.CreateCommand())
        {
            tags.Transaction = transaction; tags.CommandText = "INSERT INTO Tags (Id,Name,Type) VALUES ($id,'Family','Person')"; tags.Parameters.AddWithValue("$id", tag); await tags.ExecuteNonQueryAsync();
        }
        for (var index = 0; index < 50000; index++)
        {
            var id = NextId();
            var kind = index % 13 == 0 ? MediaKind.Unsupported : index % 7 == 0 ? MediaKind.SupportedVideo : MediaKind.SupportedImage;
            var status = index % 31 == 0 ? ArchiveFileStatus.Deleted : index % 23 == 0 ? ArchiveFileStatus.Duplicate : index % 11 == 0 ? ArchiveFileStatus.NeedsReview : ArchiveFileStatus.Processed;
            var extension = kind == MediaKind.Unsupported ? ".txt" : kind == MediaKind.SupportedVideo ? ".mp4" : ".jpg";
            var name = $"photo-{index:D6}" + extension;
            files.Parameters["$id"].Value = id;
            files.Parameters["$path"].Value = @"X:\Fixture\Original\batch\" + name;
            files.Parameters["$current"].Value = @"X:\Fixture\Managed\Photos\" + name;
            files.Parameters["$name"].Value = name; files.Parameters["$extension"].Value = extension;
            files.Parameters["$hash"].Value = index.ToString("X64", CultureInfo.InvariantCulture);
            files.Parameters["$kind"].Value = kind.ToString(); files.Parameters["$status"].Value = status.ToString(); files.Parameters["$thumbnail"].Value = thumbnail;
            await files.ExecuteNonQueryAsync();
            if (index % 17 != 0)
            {
                var date = new DateTimeOffset(1980 + index % 45, 1 + index % 12, 1 + index % 27, index % 24, index % 60, index % 60, TimeSpan.FromHours(index % 3 == 0 ? -8 : index % 3 == 1 ? 2 : 0));
                metadata.Parameters["$id"].Value = id;
                metadata.Parameters["$date"].Value = index % 19 == 0 ? DBNull.Value : date.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);
                metadata.Parameters["$ticks"].Value = index % 19 == 0 ? DBNull.Value : date.UtcTicks;
                metadata.Parameters["$confidence"].Value = ((DateConfidence)(index % 4)).ToString();
                metadata.Parameters["$title"].Value = "Fixture " + index.ToString(CultureInfo.InvariantCulture);
                await metadata.ExecuteNonQueryAsync();
            }
            if (index % 5 == 0) { links.Parameters["$id"].Value = id; links.Parameters["$tag"].Value = tag; await links.ExecuteNonQueryAsync(); }
        }
        await transaction.CommitAsync();
    }
    private static async Task<int> CountAllAsync(string database) { await using var context = PhotoArchiveDbContextFactory.Create(database); return await context.ArchiveFiles.CountAsync(); }
    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PhotoArchive.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException();
    }
    private static string BuildConfiguration =>
#if DEBUG
        "Debug";
#else
        "Release";
#endif
    private sealed record LatencyResult(string Category, double P95Milliseconds, double MedianMilliseconds, double MaximumMilliseconds, IReadOnlyList<double> SamplesMilliseconds,
        double ActionP95Milliseconds, double RenderP95Milliseconds, double SqlP95Milliseconds, IReadOnlyDictionary<string, double> LastSqlCommands);

    private sealed class CommandTimings : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly IDisposable all;
        private readonly List<IDisposable> subscriptions = [];
        public Dictionary<string, double> ByKind { get; private set; } = [];
        public double TotalMilliseconds => ByKind.Values.Sum();
        public CommandTimings() => all = DiagnosticListener.AllListeners.Subscribe(this);
        public void Reset() => ByKind = [];
        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.EntityFrameworkCore") subscriptions.Add(listener.Subscribe(this, name => name == RelationalEventId.CommandExecuted.Name));
        }
        public void OnNext(KeyValuePair<string, object?> entry)
        {
            if (entry.Value is not CommandExecutedEventData command) return;
            var sql = command.Command.CommandText;
            var kind = sql.Contains("GROUP BY", StringComparison.Ordinal) ? "summary" : sql.Contains("ORDER BY", StringComparison.Ordinal) ? "page"
                : sql.Contains("COUNT(", StringComparison.OrdinalIgnoreCase) ? "count" : "tags";
            ByKind[kind] = ByKind.GetValueOrDefault(kind) + command.Duration.TotalMilliseconds;
        }
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void Dispose() { foreach (var subscription in subscriptions) subscription.Dispose(); all.Dispose(); }
    }
}
