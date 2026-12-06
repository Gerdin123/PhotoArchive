using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.IntegrationTests;

public sealed class SqliteHomeQueryTests
{
    [Fact]
    public async Task Migration_backfills_exact_UTC_ticks_and_matches_the_model_snapshot()
    {
        using var fixture = new Fixture();
        await using var context = fixture.Context();
        await context.GetService<IMigrator>().MigrateAsync("20260623120000_AddPhotoTitle");
        var dates = new[] { DateTimeOffset.Parse("2020-01-02T03:04:05.9999999+05:45", CultureInfo.InvariantCulture),
            DateTimeOffset.Parse("1999-12-31T23:59:59.0000001-09:30", CultureInfo.InvariantCulture) };
        foreach (var date in dates)
            await context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO PhotoMetadata (ArchiveFileId,InferredTakenDate,DateConfidence) VALUES ({Guid.NewGuid()},{date.ToString("O", CultureInfo.InvariantCulture)},'High')");
        await context.Database.MigrateAsync();
        await context.Database.OpenConnectionAsync();
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT TakenDateUtcTicks FROM PhotoMetadata ORDER BY TakenDateUtcTicks";
        await using var reader = await command.ExecuteReaderAsync();
        var ticks = new List<long>();
        while (await reader.ReadAsync()) ticks.Add(reader.GetInt64(0));
        Assert.Equal(dates.Select(date => date.UtcTicks).Order(), ticks);
        Assert.False(context.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task Every_context_save_refreshes_the_derived_tick_index_including_tracked_property_edits()
    {
        using var fixture = new Fixture();
        await using var context = fixture.Context();
        await context.Database.MigrateAsync();
        var metadata = new PhotoMetadata { InferredTakenDate = new(2020, 1, 2, 3, 0, 0, TimeSpan.FromHours(5)) };
        context.PhotoMetadata.Add(metadata);
        await context.SaveChangesAsync();
        Assert.Equal(metadata.InferredTakenDate.Value.UtcTicks, metadata.TakenDateUtcTicks);
        var changed = new DateTimeOffset(2021, 6, 2, 3, 0, 0, TimeSpan.FromHours(-8)).AddTicks(1234567);
        context.Entry(metadata).Property(row => row.InferredTakenDate).CurrentValue = changed;
        context.SaveChanges();
        Assert.Equal(changed.UtcTicks, metadata.TakenDateUtcTicks);
        metadata.InferredTakenDate = null;
        await context.SaveChangesAsync();
        Assert.Null(metadata.TakenDateUtcTicks);
        context.ChangeTracker.Clear();
        Assert.Null((await context.PhotoMetadata.SingleAsync()).TakenDateUtcTicks);
    }

    [Theory]
    [InlineData(ReviewSortMode.DateAscending, 37)]
    [InlineData(ReviewSortMode.DateDescending, 37)]
    [InlineData(ReviewSortMode.FileName, 37)]
    [InlineData(ReviewSortMode.Status, 37)]
    [InlineData(ReviewSortMode.DateConfidence, 37)]
    [InlineData(ReviewSortMode.DateAscending, 10001)]
    [InlineData(ReviewSortMode.DateDescending, 10001)]
    [InlineData(ReviewSortMode.FileName, 10001)]
    [InlineData(ReviewSortMode.Status, 10001)]
    [InlineData(ReviewSortMode.DateConfidence, 10001)]
    public async Task SQL_pages_match_the_previous_order_for_offsets_nulls_enums_and_case_ties(ReviewSortMode mode, int sampleCount)
    {
        using var fixture = new Fixture();
        var samples = new List<Sample>();
        await using (var context = fixture.Context())
        {
            await context.Database.MigrateAsync();
            for (var index = 0; index < sampleCount; index++)
            {
                var name = index % 2 == 0 ? $"PHOTO-{index / 2:D2}.jpg" : $"photo-{index / 2:D2}.jpg";
                var path = @"X:\Fixture\" + (index % 2 == 0 ? "A" : "a") + @"\" + name;
                var date = index % 7 == 0 ? (DateTimeOffset?)null : new DateTimeOffset(2020, 1, 2, 3, 0, 0, TimeSpan.FromHours(index % 3)).ToOffset(TimeSpan.FromHours(index % 4));
                var file = new ArchiveFile { OriginalFileName = name, OriginalPath = path, Extension = ".jpg", MediaKind = MediaKind.SupportedImage,
                    Status = (ArchiveFileStatus)(index % 6) };
                context.ArchiveFiles.Add(file);
                var confidence = index % 5 == 0 ? DateConfidence.Unknown : (DateConfidence)(index % 4);
                if (index % 5 != 0) context.PhotoMetadata.Add(new PhotoMetadata { ArchiveFileId = file.Id, InferredTakenDate = date, DateConfidence = confidence, Title = "Fixture " + index });
                else date = null;
                samples.Add(new(file.Id, path, name, file.Status, confidence, date));
            }
            await context.SaveChangesAsync();
        }
        // The old reader first ordered paths using SQLite BINARY, then applied stable ordinal-ignore-case sorting in memory.
        var input = samples.OrderBy(row => row.Path, StringComparer.Ordinal).ToList();
        var expected = mode switch
        {
            ReviewSortMode.DateDescending => input.OrderBy(row => row.Date is null).ThenByDescending(row => row.Date).ThenBy(row => row.Path, StringComparer.OrdinalIgnoreCase),
            ReviewSortMode.FileName => input.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Path, StringComparer.OrdinalIgnoreCase),
            ReviewSortMode.Status => input.OrderBy(row => row.Status).ThenBy(row => row.Date is null).ThenBy(row => row.Date).ThenBy(row => row.Path, StringComparer.OrdinalIgnoreCase),
            ReviewSortMode.DateConfidence => input.OrderBy(row => row.Confidence).ThenBy(row => row.Date is null).ThenBy(row => row.Date).ThenBy(row => row.Path, StringComparer.OrdinalIgnoreCase),
            _ => input.OrderBy(row => row.Date is null).ThenBy(row => row.Date).ThenBy(row => row.Path, StringComparer.OrdinalIgnoreCase)
        };
        var repository = new PhotoReviewRepository(fixture.Database);
        var filter = new ReviewFilter(IncludeDeleted: true, IncludeDuplicates: true, SortMode: mode);
        var ordered = expected.Select(row => row.Id).ToArray();
        var pageSize = sampleCount == 37 ? 5 : 200;
        var totalPages = (sampleCount + pageSize - 1) / pageSize;
        var pages = sampleCount == 37 ? Enumerable.Range(1, totalPages) : new[] { 1, totalPages / 2, totalPages / 2 + 1, totalPages - 1, totalPages };
        foreach (var pageNumber in pages)
        {
            var page = await repository.GetPhotoPageAsync(filter, pageNumber, pageSize);
            Assert.Equal(samples.Count, page.TotalCount);
            Assert.Equal(totalPages, page.TotalPages);
            Assert.Equal(ordered.Skip((pageNumber - 1) * pageSize).Take(pageSize), page.Photos.Select(photo => photo.Id));
        }
        Assert.Empty((await repository.GetPhotoPageAsync(filter, int.MaxValue, 200)).Photos);
    }

    private sealed record Sample(Guid Id, string Path, string Name, ArchiveFileStatus Status, DateConfidence Confidence, DateTimeOffset? Date);
    private sealed class Fixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"photoarchive-sqlite-home-{Guid.NewGuid():N}");
        public string Database => Path.Combine(root, "archive.db");
        public PhotoArchiveDbContext Context() => PhotoArchiveDbContextFactory.Create(Database);
        public void Dispose() { SqliteConnection.ClearAllPools(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
