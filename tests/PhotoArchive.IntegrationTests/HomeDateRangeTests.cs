using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.IntegrationTests;

public sealed class HomeDateRangeTests
{
    [Fact]
    public async Task Inclusive_local_days_include_offsets_final_ticks_and_exclude_missing_dates()
    {
        using var fixture = await Fixture.CreateAsync();
        var page = await fixture.Repository.GetPhotoPageAsync(new(CalendarFrom: new(2020, 1, 2), CalendarThrough: new(2020, 1, 2)), 1, 24);
        Assert.Equal(new[] { "start.jpg", "end.jpg" }, page.Photos.Select(photo => photo.OriginalFileName));
        Assert.Equal(2, page.TotalCount);
        var unfiltered = await fixture.Repository.GetPhotoPageAsync(new(), 1, 24);
        Assert.Equal(6, unfiltered.TotalCount);
    }

    [Fact]
    public async Task Home_combines_calendar_range_with_year_decade_tags_status_and_sort_and_preserves_it_on_refresh()
    {
        using var fixture = await Fixture.CreateAsync();
        var home = new HomePageViewModel(fixture.Repository);
        await home.InitializeAsync();
        home.FromDateText = "2019-12-31";
        home.ThroughDateText = "2020-01-02";
        home.Year = "2020";
        await home.ApplyFiltersAsync();
        Assert.Equal(3, home.CurrentPhotos.Count);
        home.FromDateText = "2020-01-02";
        home.SelectedTagCandidate = home.AvailableTagOptions.Single();
        home.SelectedStatusOption = ArchiveFileStatus.Processed;
        home.SelectedSortModeOption = home.SortOptions.Single(option => option.Mode == ReviewSortMode.DateDescending);
        await home.ApplyFiltersAsync();
        Assert.Equal("start.jpg", Assert.Single(home.CurrentPhotos).OriginalFileName);
        await home.RefreshAsync();
        Assert.Equal("2020-01-02", home.FromDateText);
        Assert.Equal("2020-01-02", home.ThroughDateText);
        Assert.Single(home.SelectedTags);
        Assert.Single(home.CurrentPhotos);
        home.Year = null;
        home.Decade = "1990";
        await home.ApplyFiltersAsync();
        Assert.Empty(home.CurrentPhotos);
        home.Decade = "2020";
        await home.ApplyFiltersAsync();
        Assert.Single(home.CurrentPhotos);
        await home.ResetFiltersAsync();
        Assert.Null(home.FromDateText);
        Assert.Null(home.ThroughDateText);
        Assert.Empty(home.SelectedTags);
        Assert.Equal(6, home.CurrentPhotos.Count);
    }

    [Theory]
    [InlineData("2020-02-30", "2020-03-01", "Enter a valid calendar date.")]
    [InlineData("01/02/2020", null, "Enter dates as yyyy-MM-dd.")]
    [InlineData("10000-01-01", null, "Enter dates as yyyy-MM-dd.")]
    [InlineData("2020-01-03", "2020-01-02", "The start date must be on or before the end date.")]
    public async Task Invalid_input_retains_the_current_page_and_applied_filter_chips(string from, string? through, string error)
    {
        using var fixture = await Fixture.CreateAsync();
        var home = new HomePageViewModel(fixture.Repository, pageSize: 1);
        await home.InitializeAsync();
        await home.NextPageAsync();
        var previous = home.CurrentPhotos;
        var chips = home.ActiveFilterItems.ToArray();
        Assert.Equal(2, home.PageNumber);
        home.FromDateText = from;
        home.ThroughDateText = through;
        await home.ApplyFiltersAsync();
        Assert.Equal(error, home.DateRangeError);
        Assert.True(home.HasDateRangeError);
        Assert.Same(previous, home.CurrentPhotos);
        Assert.Equal(2, home.PageNumber);
        Assert.Equal(chips, home.ActiveFilterItems.ToArray());
        await home.NextPageAsync();
        Assert.Equal(2, home.PageNumber);
        home.FromDateText = "2020-01-02";
        home.ThroughDateText = "2020-01-02";
        await home.ApplyFiltersAsync();
        Assert.False(home.HasDateRangeError);
        Assert.Equal(1, home.PageNumber);
        Assert.Contains(home.ActiveFilterItems, chip => chip.Label == "From date: 2020-01-02");
    }

    [Fact]
    public async Task Year_and_decade_suggestions_use_the_same_local_calendar_as_date_filters()
    {
        using var fixture = await Fixture.CreateAsync();
        await using (var context = PhotoArchiveDbContextFactory.Create(fixture.Database))
        {
            foreach (var metadata in await context.PhotoMetadata.ToListAsync())
                metadata.InferredTakenDate = new(2019, 12, 31, 23, 30, 0, TimeSpan.Zero);
            await context.SaveChangesAsync();
        }
        Assert.Equal(new[] { 2020 }, await fixture.Repository.GetAvailableYearsAsync());
        Assert.Equal(new[] { 2020 }, await fixture.Repository.GetAvailableDecadesAsync());
        var home = new HomePageViewModel(fixture.Repository) { Year = "2020" };
        await home.InitializeAsync();
        Assert.Equal(6, home.CurrentPhotos.Count);
    }

    [Fact]
    public async Task Review_flags_select_explicit_status_confidence_and_missing_metadata()
    {
        using var fixture = await Fixture.CreateAsync();
        await using var context = PhotoArchiveDbContextFactory.Create(fixture.Database);
        var files = await context.ArchiveFiles.ToDictionaryAsync(file => file.OriginalFileName);
        var metadata = await context.PhotoMetadata.ToDictionaryAsync(item => item.ArchiveFileId);
        foreach (var item in metadata.Values) item.DateConfidence = DateConfidence.Medium;
        files["start.jpg"].Status = ArchiveFileStatus.NeedsReview;
        files["before.jpg"].Status = ArchiveFileStatus.Scanned;
        files["after.jpg"].Status = ArchiveFileStatus.Planned;
        metadata[files["start.jpg"].Id].DateConfidence = DateConfidence.Low;
        metadata[files["end.jpg"].Id].DateConfidence = DateConfidence.Unknown;
        context.Remove(metadata[files["unknown.jpg"].Id]);
        await context.SaveChangesAsync();

        async Task<string[]> Names(ReviewFilter filter)
        {
            var page = await fixture.Repository.GetPhotoPageAsync(filter, 1, 24);
            return page.Photos.Select(photo => photo.OriginalFileName).Order().ToArray();
        }
        Assert.Equal(["start.jpg"], await Names(new(NeedsReviewOnly: true)));
        Assert.Equal(["after.jpg", "before.jpg"], await Names(new(UnfinishedOnly: true)));
        Assert.Equal(["unknown.jpg"], await Names(new(MissingMetadataOnly: true)));
        Assert.Equal(["end.jpg", "start.jpg", "unknown.jpg"], await Names(new(UncertainDateOnly: true)));
    }

    [Fact]
    public async Task Thumbnail_filter_matches_only_the_original_name_suffix_and_returns_stored_resolution()
    {
        using var fixture = await Fixture.CreateAsync();
        await using var context = PhotoArchiveDbContextFactory.Create(fixture.Database);
        foreach (var name in new[] { "IMG_0010THM.JPG", "trip_thm.jpg", "clip_thm.jpg.bak", "full.jpg" })
        {
            var file = new ArchiveFile
            {
                OriginalFileName = name,
                OriginalPath = Path.Combine("original", name),
                CurrentPath = Path.Combine("cleaned", name == "full.jpg" ? "renamed_thm.jpg" : "copy-" + name),
                Extension = Path.GetExtension(name),
                MediaKind = MediaKind.SupportedImage,
                Status = ArchiveFileStatus.Processed
            };
            context.ArchiveFiles.Add(file);
            if (name == "IMG_0010THM.JPG")
                context.PhotoMetadata.Add(new PhotoMetadata { ArchiveFileId = file.Id, Width = 160, Height = 120 });
        }
        await context.SaveChangesAsync();

        var page = await fixture.Repository.GetPhotoPageAsync(new(ThumbnailJpegsOnly: true), 1, 24);
        Assert.Equal(2, page.TotalCount);
        Assert.Equal("160 × 120 px", Assert.Single(page.Photos, item => item.OriginalFileName == "IMG_0010THM.JPG").Resolution);
        Assert.Empty(Assert.Single(page.Photos, item => item.OriginalFileName == "trip_thm.jpg").Resolution);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"photoarchive-home-range-{Guid.NewGuid():N}");
        public string Database => Path.Combine(root, "archive.db");
        public PhotoReviewRepository Repository => new(Database, localTimeZone: TimeZoneInfo.CreateCustomTimeZone("Fixture +01", TimeSpan.FromHours(1), "Fixture", "Fixture"));
        public static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture();
            Directory.CreateDirectory(fixture.root);
            await using var context = PhotoArchiveDbContextFactory.Create(fixture.Database);
            await context.Database.MigrateAsync();
            (string Name, DateTimeOffset? Date)[] samples = [
                ("before.jpg", new(2020, 1, 1, 22, 59, 59, TimeSpan.Zero)),
                ("start.jpg", new(2020, 1, 1, 23, 0, 0, TimeSpan.Zero)),
                ("end.jpg", new DateTimeOffset(2020, 1, 2, 22, 59, 59, TimeSpan.Zero).AddTicks(9999999)),
                ("after.jpg", new(2020, 1, 2, 23, 0, 0, TimeSpan.Zero)),
                ("previous-year.jpg", new(2019, 12, 30, 12, 0, 0, TimeSpan.Zero)),
                ("unknown.jpg", null)];
            var tag = new Tag { Name = "Family", Type = TagType.Person };
            context.Tags.Add(tag);
            foreach (var (name, date) in samples)
            {
                var file = new ArchiveFile { OriginalFileName = name, OriginalPath = Path.Combine(fixture.root, name), Extension = ".jpg",
                    MediaKind = MediaKind.SupportedImage, Status = ArchiveFileStatus.Processed };
                context.ArchiveFiles.Add(file);
                context.PhotoMetadata.Add(new PhotoMetadata { ArchiveFileId = file.Id, InferredTakenDate = date });
                if (name == "start.jpg") context.PhotoTags.Add(new PhotoTag { ArchiveFileId = file.Id, TagId = tag.Id });
            }
            await context.SaveChangesAsync();
            return fixture;
        }
        public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }
}
