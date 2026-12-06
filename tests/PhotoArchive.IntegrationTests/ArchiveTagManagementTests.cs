using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.IntegrationTests;

public sealed class ArchiveTagManagementTests
{
    [Fact]
    public async Task Renaming_and_retyping_preserve_assignments_and_refresh_selected_Home_filters()
    {
        using var fixture = await Fixture.CreateAsync();
        var tag = await fixture.Tags.AttachAsync(fixture.Files[0], "Family", TagType.Person);
        await fixture.Tags.AttachAsync(fixture.Files[1], "Family", TagType.Person);
        var home = new HomePageViewModel(new PhotoReviewRepository(fixture.Database));
        await home.InitializeAsync();
        home.SelectedTagCandidate = home.AvailableTagOptions.Single();
        await home.ApplyFiltersAsync();
        Assert.Equal(2, home.CurrentPhotos.Count);
        await fixture.Tags.SaveAsync(new Tag { Id = tag.Id, Name = "  Relatives  ", Type = TagType.Custom });
        await home.RefreshAsync();
        Assert.Equal("Relatives", Assert.Single(home.SelectedTags).Name);
        Assert.Equal(TagType.Custom, Assert.Single(home.SelectedTags).Type);
        Assert.Equal("Relatives (Custom)", Assert.Single(home.SelectedTagItems).DisplayName);
        Assert.Equal(2, home.CurrentPhotos.Count);
        await using var context = fixture.Context();
        Assert.Equal(2, await context.PhotoTags.CountAsync(link => link.TagId == tag.Id));
        var audit = await context.OperationLogs.SingleAsync(log => log.OperationType == "TagUpdated");
        Assert.Contains("Family", audit.ErrorMessage);
        Assert.Contains("Relatives", audit.ErrorMessage);
        Assert.Contains(fixture.Files[0].ToString(), audit.ErrorMessage);
        await fixture.AssertFilesUnchangedAsync();
    }

    [Theory]
    [InlineData(TagType.Custom)]
    [InlineData(TagType.Place)]
    public async Task Merge_transfers_all_links_removes_overlap_and_keeps_destination_type(TagType destinationType)
    {
        using var fixture = await Fixture.CreateAsync();
        var source = await fixture.Tags.AttachAsync(fixture.Files[0], "Source", TagType.Custom);
        await fixture.Tags.AttachAsync(fixture.Files[1], "Source", TagType.Custom);
        var destination = await fixture.Tags.AttachAsync(fixture.Files[1], "Destination", destinationType);
        await fixture.Tags.AttachAsync(fixture.Files[2], "Destination", destinationType);
        var other = await fixture.Tags.AttachAsync(fixture.Files[0], "Other", TagType.Event);
        await fixture.Tags.MergeAsync(source.Id, destination.Id, confirmed: true);
        await using var context = fixture.Context();
        Assert.Null(await context.Tags.FindAsync(source.Id));
        Assert.Equal(destinationType, (await context.Tags.FindAsync(destination.Id))!.Type);
        Assert.Equal(3, await context.PhotoTags.CountAsync(link => link.TagId == destination.Id));
        Assert.Equal(0, await context.PhotoTags.CountAsync(link => link.TagId == source.Id));
        Assert.Single(await context.PhotoTags.Where(link => link.TagId == other.Id).ToListAsync());
        Assert.Single(await context.OperationLogs.Where(log => log.OperationType == "TagsMerged").ToListAsync());
        await fixture.AssertFilesUnchangedAsync();
    }

    [Fact]
    public async Task Delete_removes_only_the_selected_tag_and_its_links_and_clears_a_stale_Home_filter()
    {
        using var fixture = await Fixture.CreateAsync();
        var tag = await fixture.Tags.AttachAsync(fixture.Files[0], "Family", TagType.Person);
        await fixture.Tags.AttachAsync(fixture.Files[1], "Family", TagType.Person);
        var other = await fixture.Tags.AttachAsync(fixture.Files[0], "Other", TagType.Event);
        var home = new HomePageViewModel(new PhotoReviewRepository(fixture.Database));
        await home.InitializeAsync();
        home.SelectedTagCandidate = home.AvailableTagOptions.Single(option => option.Tag.Id == tag.Id);
        await fixture.Tags.DeleteAsync(tag.Id, confirmed: true);
        await home.RefreshAsync();
        Assert.Empty(home.SelectedTags);
        Assert.Equal(3, home.CurrentPhotos.Count);
        await using var context = fixture.Context();
        Assert.Equal(other.Id, (await context.Tags.SingleAsync()).Id);
        Assert.Equal(other.Id, (await context.PhotoTags.SingleAsync()).TagId);
        Assert.Equal(3, await context.ArchiveFiles.CountAsync());
        Assert.Contains("Family", (await context.OperationLogs.SingleAsync(log => log.OperationType == "TagDeleted")).ErrorMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Colliding_rename_or_retype_is_rejected_without_partial_changes(bool retype)
    {
        using var fixture = await Fixture.CreateAsync();
        var source = await fixture.Tags.AttachAsync(fixture.Files[0], retype ? "Family" : "Source", TagType.Custom);
        await fixture.Tags.AttachAsync(fixture.Files[1], "Family", TagType.Person);
        var before = (await fixture.Tags.ListAsync()).Select(tag => (tag.Id, tag.Name, tag.Type)).ToArray();
        await Assert.ThrowsAsync<TagCollisionException>(() => fixture.Tags.SaveAsync(new Tag { Id = source.Id, Name = " Family ", Type = TagType.Person }));
        Assert.Equal(before, (await fixture.Tags.ListAsync()).Select(tag => (tag.Id, tag.Name, tag.Type)).ToArray());
        await using var context = fixture.Context();
        Assert.Equal(2, await context.PhotoTags.CountAsync());
        Assert.Empty(await context.OperationLogs.Where(log => log.OperationType == "TagUpdated").ToListAsync());
    }

    [Theory]
    [InlineData("unconfirmed-merge")]
    [InlineData("unconfirmed-delete")]
    [InlineData("same-tag")]
    [InlineData("missing-source")]
    [InlineData("missing-destination")]
    public async Task Invalid_mutations_leave_tags_and_links_unchanged(string scenario)
    {
        using var fixture = await Fixture.CreateAsync();
        var source = await fixture.Tags.AttachAsync(fixture.Files[0], "Source", TagType.Custom);
        var destination = await fixture.Tags.AttachAsync(fixture.Files[1], "Destination", TagType.Place);
        var task = scenario switch
        {
            "unconfirmed-delete" => fixture.Tags.DeleteAsync(source.Id, false),
            "unconfirmed-merge" => fixture.Tags.MergeAsync(source.Id, destination.Id, false),
            "same-tag" => fixture.Tags.MergeAsync(source.Id, source.Id, true),
            "missing-source" => fixture.Tags.MergeAsync(Guid.NewGuid(), destination.Id, true),
            _ => fixture.Tags.MergeAsync(source.Id, Guid.NewGuid(), true)
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => task);
        Assert.Equal(2, (await fixture.Tags.ListAsync()).Count);
        await using var context = fixture.Context();
        Assert.Equal(2, await context.PhotoTags.CountAsync());
        Assert.Empty(await context.OperationLogs.Where(log => log.OperationType == "TagsMerged" || log.OperationType == "TagDeleted").ToListAsync());
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("merge")]
    [InlineData("delete")]
    [InlineData("attach")]
    public async Task Database_failure_rolls_back_tag_links_names_and_audit_as_one_transaction(string operation)
    {
        using var fixture = await Fixture.CreateAsync();
        var source = await fixture.Tags.AttachAsync(fixture.Files[0], "Source", TagType.Custom);
        var destination = await fixture.Tags.AttachAsync(fixture.Files[1], "Destination", TagType.Place);
        await using (var context = fixture.Context())
            await context.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailTagAudit BEFORE INSERT ON OperationLogs BEGIN SELECT RAISE(FAIL, 'fixture audit failure'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => operation switch
        {
            "rename" => fixture.Tags.SaveAsync(new Tag { Id = source.Id, Name = "Renamed", Type = TagType.Event }),
            "merge" => fixture.Tags.MergeAsync(source.Id, destination.Id, true),
            "delete" => fixture.Tags.DeleteAsync(source.Id, true),
            _ => fixture.Tags.AttachAsync(fixture.Files[2], "New", TagType.Event)
        });
        await using var verification = fixture.Context();
        Assert.Equal(2, await verification.Tags.CountAsync());
        Assert.Equal("Source", (await verification.Tags.FindAsync(source.Id))!.Name);
        Assert.Equal(TagType.Custom, (await verification.Tags.FindAsync(source.Id))!.Type);
        Assert.Equal(2, await verification.PhotoTags.CountAsync());
    }

    [Fact]
    public async Task Tag_identity_retains_existing_case_and_type_rules_and_duplicate_attachment_is_idempotent()
    {
        using var fixture = await Fixture.CreateAsync();
        var first = await fixture.Tags.AttachAsync(fixture.Files[0], "Family", TagType.Person);
        var same = await fixture.Tags.AttachAsync(fixture.Files[0], " Family ", TagType.Person);
        Assert.Equal(first.Id, same.Id);
        await fixture.Tags.AttachAsync(fixture.Files[0], "family", TagType.Person);
        await fixture.Tags.AttachAsync(fixture.Files[0], "Family", TagType.Event);
        Assert.Equal(3, (await fixture.Tags.ListAsync()).Count);
        await using var context = fixture.Context();
        Assert.Equal(3, await context.PhotoTags.CountAsync());
        Assert.Equal(3, await context.OperationLogs.CountAsync(log => log.OperationType == "TagAdded"));
    }

    [Fact]
    public async Task Invalid_attachment_does_not_create_an_unused_tag()
    {
        using var fixture = await Fixture.CreateAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Tags.AttachAsync(Guid.NewGuid(), "Family", TagType.Person));
        Assert.Empty(await fixture.Tags.ListAsync());
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"photoarchive-tag-management-{Guid.NewGuid():N}");
        public string Database => Path.Combine(root, "archive.db");
        public Guid[] Files { get; } = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        public SqliteTagRepository Tags => new(Database);
        public PhotoArchiveDbContext Context() => PhotoArchiveDbContextFactory.Create(Database);
        public static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture();
            Directory.CreateDirectory(fixture.root);
            await using var context = fixture.Context();
            await context.Database.MigrateAsync();
            foreach (var id in fixture.Files)
            {
                var path = Path.Combine(fixture.root, id + ".jpg");
                await File.WriteAllTextAsync(path, "fixture bytes");
                context.ArchiveFiles.Add(new ArchiveFile { Id = id, OriginalPath = path, OriginalFileName = Path.GetFileName(path), Extension = ".jpg",
                    MediaKind = MediaKind.SupportedImage, Status = ArchiveFileStatus.Processed });
                context.PhotoMetadata.Add(new PhotoMetadata { ArchiveFileId = id, InferredTakenDate = new(2020, 1, 2, 3, 0, 0, TimeSpan.Zero), DateConfidence = DateConfidence.High });
            }
            await context.SaveChangesAsync();
            return fixture;
        }
        public async Task AssertFilesUnchangedAsync() { foreach (var id in Files) Assert.Equal("fixture bytes", await File.ReadAllTextAsync(Path.Combine(root, id + ".jpg"))); }
        public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }
}
