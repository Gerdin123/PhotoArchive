using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.IntegrationTests;

public sealed class ViewModelSeparationTests
{
    [Fact]
    public async Task HomePageViewModel_filters_pages_and_selects_without_controls()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-home-vm-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(root);

        try
        {
            var taggedId = Guid.NewGuid();
            var untaggedId = Guid.NewGuid();
            var tagId = Guid.NewGuid();
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.AddRange(
                    CreateArchiveFile(taggedId, root, "tagged.jpg"),
                    CreateArchiveFile(untaggedId, root, "untagged.jpg"));
                dbContext.PhotoMetadata.AddRange(
                    new PhotoMetadata
                    {
                        ArchiveFileId = taggedId,
                        InferredTakenDate = new DateTimeOffset(2020, 5, 1, 0, 0, 0, TimeSpan.Zero),
                        DateConfidence = DateConfidence.High
                    },
                    new PhotoMetadata
                    {
                        ArchiveFileId = untaggedId,
                        InferredTakenDate = new DateTimeOffset(2021, 5, 1, 0, 0, 0, TimeSpan.Zero),
                        DateConfidence = DateConfidence.High
                    });
                dbContext.Tags.Add(new Tag { Id = tagId, Name = "Family", Type = TagType.Person });
                dbContext.PhotoTags.Add(new PhotoTag { ArchiveFileId = taggedId, TagId = tagId });
                await dbContext.SaveChangesAsync();
            }

            var viewModel = new HomePageViewModel(new PhotoReviewRepository(databasePath));
            await viewModel.InitializeAsync(DefaultHomeFilter());

            Assert.Equal(2, viewModel.CurrentPhotos.Count);
            Assert.Equal(2, viewModel.PhotoItems.Count);
            Assert.Equal([2020, 2021], viewModel.AvailableYears);
            var tag = Assert.Single(viewModel.GetAvailableTagOptions());
            viewModel.SelectedTagCandidate = Assert.Single(viewModel.AvailableTagOptions);
            Assert.Single(viewModel.SelectedTagItems);
            Assert.Contains(viewModel.AvailableTagOptions, item => item.Tag.Id == tag.Id);

            await viewModel.ApplyFiltersAsync(DefaultHomeFilter());

            var photo = Assert.Single(viewModel.CurrentPhotos);
            var photoItem = Assert.Single(viewModel.PhotoItems);
            Assert.Equal(taggedId, photo.Id);
            Assert.Equal(taggedId, photoItem.Photo.Id);
            viewModel.SelectPhoto(photo);
            Assert.Equal(taggedId, viewModel.SelectedPhoto?.Id);
            Assert.Contains("Page 1 of 1", viewModel.PageText);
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

    [Fact]
    public async Task HomePageViewModel_exposes_mockup_header_filters_and_pager_state_without_controls()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-home-mockup-vm-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(root);

        try
        {
            var imageId = Guid.NewGuid();
            var videoId = Guid.NewGuid();
            var duplicateId = Guid.NewGuid();
            var deletedId = Guid.NewGuid();
            var tagId = Guid.NewGuid();
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.AddRange(
                    CreateArchiveFile(imageId, root, "image.jpg"),
                    CreateArchiveFile(videoId, root, "clip.mp4", MediaKind.SupportedVideo, ArchiveFileStatus.Processed),
                    CreateArchiveFile(duplicateId, root, "copy.jpg", MediaKind.Duplicate, ArchiveFileStatus.Duplicate),
                    CreateArchiveFile(deletedId, root, "deleted.jpg", MediaKind.SupportedImage, ArchiveFileStatus.Deleted));
                dbContext.PhotoMetadata.AddRange(
                    new PhotoMetadata
                    {
                        ArchiveFileId = imageId,
                        InferredTakenDate = new DateTimeOffset(2020, 5, 1, 0, 0, 0, TimeSpan.Zero),
                        DateConfidence = DateConfidence.High
                    },
                    new PhotoMetadata
                    {
                        ArchiveFileId = videoId,
                        InferredTakenDate = new DateTimeOffset(2020, 5, 2, 0, 0, 0, TimeSpan.Zero),
                        DateConfidence = DateConfidence.Low
                    },
                    new PhotoMetadata
                    {
                        ArchiveFileId = duplicateId,
                        InferredTakenDate = new DateTimeOffset(2020, 5, 3, 0, 0, 0, TimeSpan.Zero),
                        DateConfidence = DateConfidence.High
                    },
                    new PhotoMetadata
                    {
                        ArchiveFileId = deletedId,
                        InferredTakenDate = new DateTimeOffset(2020, 5, 4, 0, 0, 0, TimeSpan.Zero),
                        DateConfidence = DateConfidence.High
                    });
                dbContext.Tags.Add(new Tag { Id = tagId, Name = "Vacation", Type = TagType.Event });
                dbContext.PhotoTags.Add(new PhotoTag { ArchiveFileId = imageId, TagId = tagId });
                await dbContext.SaveChangesAsync();
            }

            var viewModel = new HomePageViewModel(new PhotoReviewRepository(databasePath));
            await viewModel.InitializeAsync(DefaultHomeFilter());

            Assert.Equal(root, viewModel.ArchiveRootText);
            Assert.Equal(databasePath, viewModel.DatabasePathText);
            Assert.Equal("2", viewModel.VisibleCountText);
            Assert.Equal("1", viewModel.ImageCountText);
            Assert.Equal("1", viewModel.VideoCountText);
            Assert.Equal("1", viewModel.DuplicateCountText);
            Assert.Equal("0", viewModel.UnsupportedCountText);
            Assert.Equal("1", viewModel.DeletedCountText);
            Assert.Equal("Page 1 of 1", viewModel.PageTitle);
            Assert.Contains("2 visible on this page - 2 matching files - sorted by date ascending", viewModel.PageSummaryText);
            Assert.Contains("Showing 1-2 of 2 matching files", viewModel.PagerSummaryText);

            var tag = Assert.Single(viewModel.GetAvailableTagOptions());
            viewModel.SearchText = "image";
            viewModel.Year = "2020";
            Assert.Equal(new DirectoryInfo(root).Name, viewModel.ArchiveName);
            viewModel.SelectedTagCandidate = Assert.Single(viewModel.AvailableTagOptions);
            await viewModel.ApplyFiltersAsync();

            Assert.Contains(viewModel.ActiveFilterItems, item => item.Label == "Search: image");
            Assert.Contains(viewModel.ActiveFilterItems, item => item.Label == "Year: 2020");
            Assert.Contains(viewModel.ActiveFilterItems, item => item.Label == "Vacation (Event)");
            viewModel.FilterTab = 1;
            viewModel.UncertainDateOnly = true;
            await viewModel.ApplyFiltersAsync();
            Assert.Equal(videoId, Assert.Single(viewModel.CurrentPhotos).Id);
            Assert.Equal("Uncertain date", Assert.Single(viewModel.ActiveFilterItems).Label);
            await viewModel.ResetFiltersAsync();
            Assert.Equal("image", viewModel.SearchText);
            viewModel.FilterTab = 0;
            await viewModel.ApplyFiltersAsync();
            Assert.Equal(imageId, Assert.Single(viewModel.CurrentPhotos).Id);

            await viewModel.ResetFiltersAsync();

            Assert.Empty(viewModel.ActiveFilterItems);
            Assert.Null(viewModel.SearchText);
            Assert.Null(viewModel.Year);
            Assert.False(viewModel.UncertainOrUnprocessedOnly);
            Assert.Empty(viewModel.SelectedTags);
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

    [Fact]
    public async Task EditPageViewModel_updates_title_tags_and_date_without_controls()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-edit-vm-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(root);

        try
        {
            var fileId = Guid.NewGuid();
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.Add(CreateArchiveFile(fileId, root, "photo.jpg"));
                dbContext.PhotoMetadata.Add(new PhotoMetadata
                {
                    ArchiveFileId = fileId,
                    InferredTakenDate = new DateTimeOffset(2020, 1, 2, 3, 4, 0, TimeSpan.Zero),
                    DateConfidence = DateConfidence.High,
                    CameraMake = "Nikon",
                    CameraModel = "Z 6",
                    Width = 6048,
                    Height = 4024
                });
                await dbContext.SaveChangesAsync();
            }

            var repository = new PhotoReviewRepository(databasePath);
            var photo = Assert.Single((await repository.GetPhotoPageAsync(DefaultReviewFilter(), 1, 10)).Photos);
            var viewModel = new EditPageViewModel(repository, photo, [photo]);

            Assert.True(await viewModel.InitializeAsync());
            Assert.Equal("Invalid date.", await viewModel.CorrectDateAsync("not-a-date"));
            Assert.Equal("Title saved.", await viewModel.SaveTitleAsync("Summer"));
            Assert.Equal("Tag added.", await viewModel.AddTagAsync("Vacation", TagType.Event));
            Assert.Equal("Date saved.", await viewModel.CorrectDateAsync("2022-06-07 08:09"));

            Assert.NotNull(viewModel.Details);
            Assert.Contains("Title: Summer", viewModel.MetadataText);
            Assert.Contains("Camera: Nikon Z 6", viewModel.MetadataText);
            Assert.Contains("Size: 6048 x 4024", viewModel.MetadataText);
            Assert.Contains("Vacation", viewModel.Details!.Tags.Select(tag => tag.Name));
            Assert.Equal(2022, viewModel.Details.Photo.InferredTakenDate?.Year);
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

    [Fact]
    public void SetupPageViewModel_applies_path_defaults_without_controls()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-vm-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var customOutput = Path.Combine(root, "custom-output");
        var settingsPath = Path.Combine(root, "settings.json");

        try
        {
            var viewModel = new SetupPageViewModel(
                Path.Combine(root, "photoarchive.db"),
                new DirectorySetupSettingsStore(settingsPath));

            viewModel.ApplyInputFolder(input);

            Assert.Equal(Path.GetFullPath(input), viewModel.InputRoot);
            Assert.Equal(Path.GetFullPath(input) + "cleaned", viewModel.OutputRoot);
            Assert.Equal(Path.Combine(Path.GetFullPath(input) + "cleaned", DirectorySetupDefaults.DatabaseFileName), viewModel.DatabasePath);

            viewModel.ApplyOutputFolder(Path.Combine(input, "cleaned"));
            Assert.True(viewModel.HasOutputPathError);
            Assert.Contains("sibling folder", viewModel.OutputPathErrorDetail);

            viewModel.ApplyOutputFolder(customOutput);

            Assert.Equal(Path.GetFullPath(customOutput), viewModel.OutputRoot);
            Assert.Equal(Path.Combine(Path.GetFullPath(customOutput), DirectorySetupDefaults.DatabaseFileName), viewModel.DatabasePath);
            Assert.False(viewModel.HasOutputPathError);

            var typedOutput = Path.Combine(root, "typed-output");
            viewModel.ApplyManualSelection(
                input,
                typedOutput,
                viewModel.DatabasePath,
                forceClean: false,
                PreprocessorEngine.CSharpInProcess);

            Assert.Equal(Path.GetFullPath(typedOutput), viewModel.OutputRoot);
            Assert.Equal(Path.Combine(Path.GetFullPath(typedOutput), DirectorySetupDefaults.DatabaseFileName), viewModel.DatabasePath);
            Assert.Equal(PreprocessorEngine.CSharpInProcess, viewModel.PreprocessorEngine);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static HomeFilterState DefaultHomeFilter()
    {
        return new HomeFilterState(
            SearchText: null,
            Year: null,
            Decade: null,
            Status: null,
            NoTagsOnly: false,
            DuplicatesOnly: false,
            IncludeDuplicates: false,
            IncludeUnsupported: false,
            IncludeDeleted: false,
            UncertainOrUnprocessedOnly: false,
            MediaType: ReviewMediaTypeFilter.All,
            SortMode: ReviewSortMode.DateAscending);
    }

    private static ReviewFilter DefaultReviewFilter()
    {
        return new ReviewFilter(SortMode: ReviewSortMode.DateAscending);
    }

    private static ArchiveFile CreateArchiveFile(
        Guid id,
        string root,
        string fileName,
        MediaKind mediaKind = MediaKind.SupportedImage,
        ArchiveFileStatus status = ArchiveFileStatus.Processed)
    {
        return new ArchiveFile
        {
            Id = id,
            OriginalPath = Path.Combine(root, fileName),
            CurrentPath = Path.Combine(root, fileName),
            OriginalFileName = fileName,
            Extension = Path.GetExtension(fileName),
            FileSizeBytes = 1,
            Sha256Hash = $"hash-{id:N}",
            MediaKind = mediaKind,
            Status = status
        };
    }
}
