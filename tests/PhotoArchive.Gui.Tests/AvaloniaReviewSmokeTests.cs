using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Persistence;
using SkiaSharp;

namespace PhotoArchive.IntegrationTests;

[Collection("Avalonia GUI")]
public sealed class AvaloniaReviewSmokeTests
{
    [AvaloniaFact]
    public void SetupPage_constructs_mockup_sections_and_primary_controls()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-page-{Guid.NewGuid():N}");
        var setupPage = new SetupPage(
            Path.Combine(root, "photoarchive.db"),
            _ => Task.CompletedTask,
            _ => { },
            new DirectorySetupSettingsStore(Path.Combine(root, "settings.json")));

        Assert.NotNull(setupPage.FindControl<TextBox>("InputPathTextBox"));
        Assert.NotNull(setupPage.FindControl<TextBox>("OutputPathTextBox"));
        Assert.NotNull(setupPage.FindControl<TextBox>("DatabasePathTextBox"));
        Assert.NotNull(setupPage.FindControl<ComboBox>("PreprocessorComboBox"));
        Assert.NotNull(setupPage.FindControl<CheckBox>("ForceCleanCheckBox"));

        var text = GetTextBlocks(setupPage).Select(textBlock => textBlock.Text).ToArray();
        Assert.Contains("1. Select Directories", text);
        Assert.Contains("2. Progress", text);
        Assert.Contains(SetupPlanText.Title, text);
        Assert.Contains("Waiting for your approval", text);
        Assert.Contains("3. Summary", text);
        Assert.Contains("Directory Setup Failed", text);
        Assert.Contains("Total files", text);
        Assert.Contains("Total bytes", text);
        Assert.Contains("Elapsed time", text);
        Assert.Contains("ETA", text);

        var buttons = GetButtons(setupPage).Select(button => button.Content).OfType<string>().ToArray();
        Assert.Contains("Check archive", buttons);
        Assert.Contains(SetupPlanText.Approve, buttons);
        Assert.Contains(SetupPlanText.Cancel, buttons);
        Assert.Contains("Open Home", buttons);
        Assert.Contains("Back to Folders", buttons);
    }

    [AvaloniaFact]
    public void Application_uses_light_theme_for_high_contrast_on_light_surfaces()
    {
        var application = Avalonia.Application.Current!;

        Assert.Equal(ThemeVariant.Light, application.RequestedThemeVariant);
    }

    [AvaloniaFact]
    public void SetupPage_can_return_to_folder_selection_after_error_without_reusing_visual_parent()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-ui-error-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var setupPage = new SetupPage(
                Path.Combine(root, "photoarchive.db"),
                _ => Task.CompletedTask,
                _ => { },
                new DirectorySetupSettingsStore(Path.Combine(root, "settings.json")));

            var method = typeof(SetupPage).GetMethod(
                "ShowErrorStage",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            method.Invoke(setupPage, [new InvalidOperationException("Expected failure")]);
            var backButton = GetButtons(setupPage).Single(button => Equals(button.Content, "Back to Folders"));

            backButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            Assert.IsType<ScrollViewer>(setupPage.Content);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [AvaloniaFact]
    public void SetupPage_updates_default_database_path_when_output_path_text_is_edited()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-ui-output-edit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var setupPage = new SetupPage(
                Path.Combine(root, "photoarchive.db"),
                _ => Task.CompletedTask,
                _ => { },
                new DirectorySetupSettingsStore(Path.Combine(root, "settings.json")));
            var inputTextBox = GetNamedControl<TextBox>(setupPage, "InputPathTextBox");
            var outputTextBox = GetNamedControl<TextBox>(setupPage, "OutputPathTextBox");
            var databaseTextBox = GetNamedControl<TextBox>(setupPage, "DatabasePathTextBox");
            var input = Path.Combine(root, "Example");

            inputTextBox.Text = input;
            outputTextBox.Text = input + "cleaned";
            databaseTextBox.Text = Path.Combine(input + "cleaned", DirectorySetupDefaults.DatabaseFileName);

            outputTextBox.Text += "3";

            Assert.Equal(input + "cleaned3", outputTextBox.Text);
            Assert.Equal(Path.Combine(Path.GetFullPath(input + "cleaned3"), DirectorySetupDefaults.DatabaseFileName), databaseTextBox.Text);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [AvaloniaFact]
    public async Task Review_pages_construct_and_initialize_for_directory_home_and_edit_flow()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-ui-smoke-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(root);

        try
        {
            var fileId = Guid.NewGuid();
            var tiffId = Guid.NewGuid();
            var tagId = Guid.NewGuid();
            var tiffPath = Path.Combine(root, "scan.tif");
            await File.WriteAllBytesAsync(Path.Combine(root, "photo.jpg"), [0xff, 0xd8, 0xff, 0x00]);
            await File.WriteAllBytesAsync(tiffPath, new byte[] { 0x49, 0x49, 0x2a, 0x00 });
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.AddRange(
                    new ArchiveFile
                    {
                        Id = fileId,
                        OriginalPath = Path.Combine(root, "photo.jpg"),
                        CurrentPath = Path.Combine(root, "photo.jpg"),
                        OriginalFileName = "photo.jpg",
                        Extension = ".jpg",
                        FileSizeBytes = 1,
                        Sha256Hash = "hash",
                        MediaKind = MediaKind.SupportedImage,
                        Status = ArchiveFileStatus.Processed
                    },
                    new ArchiveFile
                    {
                        Id = tiffId,
                        OriginalPath = tiffPath,
                        CurrentPath = tiffPath,
                        OriginalFileName = "scan.tif",
                        Extension = ".tif",
                        FileSizeBytes = 4,
                        Sha256Hash = "tiff-hash",
                        MediaKind = MediaKind.SupportedImage,
                        Status = ArchiveFileStatus.Processed
                    });
                dbContext.PhotoMetadata.AddRange(
                    new PhotoMetadata
                    {
                        ArchiveFileId = fileId,
                        InferredTakenDate = new DateTimeOffset(2020, 1, 2, 3, 4, 0, TimeSpan.Zero),
                        DateConfidence = DateConfidence.High
                    },
                    new PhotoMetadata
                    {
                        ArchiveFileId = tiffId,
                        InferredTakenDate = new DateTimeOffset(2020, 1, 3, 3, 4, 0, TimeSpan.Zero),
                        DateConfidence = DateConfidence.High
                    });
                dbContext.Tags.Add(new Tag { Id = tagId, Name = "Family", Type = TagType.Person });
                dbContext.PhotoTags.Add(new PhotoTag { ArchiveFileId = fileId, TagId = tagId });
                await dbContext.SaveChangesAsync();
            }

            var setupOpened = false;
            var statuses = new List<string>();
            var setupPage = new SetupPage(
                databasePath,
                result =>
                {
                    setupOpened = result.FileCount > 0;
                    return Task.CompletedTask;
                },
                statuses.Add,
                new DirectorySetupSettingsStore(Path.Combine(root, "settings.json")));

            Assert.IsType<ScrollViewer>(setupPage.Content);
            Assert.False(setupOpened);

            var repository = new PhotoReviewRepository(databasePath);
            ReviewPhoto? selectedPhoto = null;
            var homePage = new HomePage(repository, statuses.Add, photo => selectedPhoto = photo, _ => Task.CompletedTask);
            await homePage.InitializeAsync();

            Assert.Equal(2, homePage.CurrentPhotos.Count);
            var photo = Assert.Single(homePage.CurrentPhotos, item => item.Id == fileId);
            var tiffPhoto = Assert.Single(homePage.CurrentPhotos, item => item.Id == tiffId);
            Assert.IsType<Grid>(homePage.Content);
            var noTagsCheckBox = GetNamedControl<CheckBox>(homePage, "NoTagsCheckBox");
            var tagFilterComboBox = GetNamedControl<ComboBox>(homePage, "TagFilterComboBox");
            var mediaTypeComboBox = GetNamedControl<ComboBox>(homePage, "MediaTypeComboBox");
            var sortComboBox = GetNamedControl<ComboBox>(homePage, "SortComboBox");
            var homeViewModel = Assert.IsType<HomePageViewModel>(homePage.DataContext);
            Assert.Equal("No tags", noTagsCheckBox.Content);
            var tagCandidate = Assert.Single(homeViewModel.AvailableTagOptions);
            Assert.Equal("Add tag filter", tagFilterComboBox.PlaceholderText);
            homeViewModel.SelectedTagCandidate = tagCandidate;
            Assert.Null(homeViewModel.SelectedTagCandidate);
            Assert.Equal(tagId, Assert.Single(homeViewModel.SelectedTags).Id);
            Assert.Contains(homeViewModel.AvailableTagOptions, item => item.Tag.Id == tagId);
            Assert.Contains(homeViewModel.ActiveFilterItems, item => item.Label == "Family (Person)");
            Assert.Equal(["All", "Images only", "Videos only"], mediaTypeComboBox.ItemsSource!.Cast<string>().ToArray());
            Assert.Equal(
                ["Date ascending", "Date descending", "Name", "Review status", "Date confidence"],
                sortComboBox.ItemsSource!.Cast<SortPickerItem>().Select(item => item.Label).ToArray());
            mediaTypeComboBox.SelectedItem = "All";
            sortComboBox.SelectedItem = homeViewModel.SortOptions.Single(item => item.Mode == ReviewSortMode.FileName);
            mediaTypeComboBox.SelectedItem = "Videos only";
            Assert.Equal("Videos only", homeViewModel.SelectedMediaTypeOption);
            Assert.Equal(ReviewSortMode.FileName, Assert.IsType<SortPickerItem>(homeViewModel.SelectedSortModeOption).Mode);
            sortComboBox.SelectedItem = null;
            await homeViewModel.ApplyFiltersAsync();
            Assert.False(homePage.AreAdvancedFiltersVisible);

            var editPage = new EditPage(repository, photo, homePage.CurrentPhotos, statuses.Add, () => Task.CompletedTask);
            await editPage.InitializeAsync();
            var tiffEditPage = new EditPage(repository, tiffPhoto, homePage.CurrentPhotos, statuses.Add, () => Task.CompletedTask);
            await tiffEditPage.InitializeAsync();

            var editGrid = Assert.IsType<Grid>(editPage.Content);
            Assert.IsType<Grid>(tiffEditPage.Content);
            var imagePreview = Assert.IsType<PhotoInspectionControl>(
                GetNamedControl<ContentControl>(editPage, "PreviewContent")?.Content);
            var tiffPreview = Assert.IsType<PhotoInspectionControl>(
                GetNamedControl<ContentControl>(tiffEditPage, "PreviewContent")?.Content);
            Assert.Equal(photo.CurrentPath ?? photo.OriginalPath, imagePreview.SourcePath);
            Assert.Equal(tiffPhoto.CurrentPath ?? tiffPhoto.OriginalPath, tiffPreview.SourcePath);
            Assert.Contains(ImageInspectionText.Fit, GetButtons(imagePreview).Select(button => button.Content));
            Assert.Contains(ImageInspectionText.ActualSize, GetButtons(imagePreview).Select(button => button.Content));
            Assert.NotNull(GetNamedControl<GridSplitter>(editPage, "LayoutSplitter"));
            Assert.Null(typeof(EditPage).GetField(
                "correctionReasonTextBox",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic));
            Assert.NotNull(GetNamedControl<TextBox>(editPage, "TitleTextBox"));
            Assert.Contains(GetListBoxes(editPage), listBox => listBox.Height == 180);
            Assert.Contains(GetListBoxes(editPage), listBox => listBox.Height == 240);
            Assert.Contains("Mark as duplicate of", GetTextBlocks(editPage).Select(textBlock => textBlock.Text));
            Assert.Contains("Write XMP sidecar", GetButtons(editPage).Select(button => button.Content));
            Assert.NotEmpty(statuses);
            Assert.Null(selectedPhoto);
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

    [AvaloniaFact]
    public async Task Home_photo_card_click_opens_edit_for_that_image()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-ui-click-edit-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(root);

        try
        {
            var fileId = Guid.NewGuid();
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.Add(new ArchiveFile
                {
                    Id = fileId,
                    OriginalPath = Path.Combine(root, "photo.jpg"),
                    CurrentPath = Path.Combine(root, "photo.jpg"),
                    OriginalFileName = "photoTHM.jpg",
                    Extension = ".jpg",
                    FileSizeBytes = 1,
                    Sha256Hash = "hash",
                    MediaKind = MediaKind.SupportedImage,
                    Status = ArchiveFileStatus.Processed
                });
                dbContext.PhotoMetadata.Add(new PhotoMetadata
                {
                    ArchiveFileId = fileId,
                    InferredTakenDate = new DateTimeOffset(2020, 1, 2, 3, 4, 0, TimeSpan.Zero),
                    DateConfidence = DateConfidence.High,
                    Width = 160,
                    Height = 120
                });
                await dbContext.SaveChangesAsync();
            }

            ReviewPhoto? openedPhoto = null;
            var store = new DirectorySetupSettingsStore(Path.Combine(root, "settings.json"));
            var appearance = new ApplicationSettingsViewModel(store);
            var homePage = new HomePage(
                new PhotoReviewRepository(databasePath),
                _ => { },
                _ => { },
                photo =>
                {
                    openedPhoto = photo;
                    return Task.CompletedTask;
                }, appearance);

            await homePage.InitializeAsync();
            var scroll = homePage.FindControl<ScrollViewer>("HomeScroll")!;
            var gallery = homePage.FindControl<Border>("Gallery")!;
            var pager = homePage.FindControl<Border>("Pager")!;
            var window = new Window { Width = 720, Height = 940, Content = homePage };
            window.Show();
            try
            {
                foreach (var width in new[] { 720, 1280 })
                {
                    window.Width = width;
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    appearance.IsArchivePanelExpanded = false;
                    Assert.IsType<HomePageViewModel>(homePage.DataContext).IsFilterPanelExpanded = false;
                    window.UpdateLayout();
                    var collapsedGalleryTop = gallery.TranslatePoint(default, homePage)!.Value.Y;
                    foreach (var (archive, filters) in new[] { (true, false), (false, true), (true, true) })
                    {
                        appearance.IsArchivePanelExpanded = archive;
                        Assert.IsType<HomePageViewModel>(homePage.DataContext).IsFilterPanelExpanded = filters;
                        window.UpdateLayout();
                        Assert.True(gallery.TranslatePoint(default, homePage)!.Value.Y > collapsedGalleryTop);
                    }

                    appearance.IsArchivePanelExpanded = false;
                    appearance.IsFilterPanelExpanded = false;
                    window.UpdateLayout();
                    var card = Assert.Single(gallery.GetVisualDescendants().OfType<LayoutTransformControl>());
                    double baseWidth = 0;
                    foreach (var percent in new[] { 100, 125, 150, 175, 200 })
                    {
                        appearance.PhotoCardSizePercent = percent;
                        appearance.SaveAppearanceCommand.Execute(null);
                        window.UpdateLayout();
                        if (percent == 100)
                            baseWidth = card.Bounds.Width;
                        Assert.True(baseWidth > 0);
                        Assert.InRange(Math.Abs(baseWidth * percent / 100d - card.Bounds.Width), 0, 1);
                    }
                }

                window.Height = 400;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var pagerTop = pager.TranslatePoint(default, homePage)!.Value.Y;
                var archiveHeader = homePage.FindControl<TextBlock>("ArchiveNameTextBlock")!;
                var filterHeader = homePage.GetVisualDescendants().OfType<Expander>()
                    .Single(expander => expander.Header is Grid);
                scroll.ScrollToEnd();
                window.UpdateLayout();
                Assert.True(scroll.Offset.Y > 0);
                Assert.True(archiveHeader.TranslatePoint(default, scroll)!.Value.Y + archiveHeader.Bounds.Height <= 0);
                Assert.True(filterHeader.TranslatePoint(default, scroll)!.Value.Y + filterHeader.Bounds.Height <= 0);
                Assert.Equal(pagerTop, pager.TranslatePoint(default, homePage)!.Value.Y);
                Assert.DoesNotContain(gallery.GetVisualDescendants(), control => control is ScrollViewer);
                scroll.ScrollToHome();
                window.UpdateLayout();

                var reloaded = new ApplicationSettingsViewModel(store);
                Assert.False(reloaded.IsArchivePanelExpanded);
                Assert.False(reloaded.IsFilterPanelExpanded);
                Assert.Equal(200, reloaded.PhotoCardSizePercent);

                var homeModel = Assert.IsType<HomePageViewModel>(homePage.DataContext);
                homeModel.SearchText = "photo";
                await homeModel.ApplyFiltersAsync();
                var reset = homePage.FindControl<Button>("CollapsedResetFiltersButton")!;
                Assert.True(reset.IsVisible);
                Assert.Same(homeModel.ResetFiltersCommand, reset.Command);
                var language = PhotoArchive.App.Localization.LanguageStore.Current;
                var previous = language.Language;
                try
                {
                    language.SetLanguage("sv");
                    Assert.Equal("Återställ", reset.Content);
                    language.SetLanguage("en");
                    Assert.Equal("Reset", reset.Content);
                }
                finally { language.SetLanguage(previous); }
                await homeModel.ResetFiltersAsync();
                Assert.False(reset.IsVisible);

                homeModel.FilterTab = 1;
                homeModel.IsFilterPanelExpanded = true;
                var thumbnailFilter = homePage.FindControl<CheckBox>("ThumbnailJpegsCheckBox")!;
                thumbnailFilter.IsChecked = true;
                await homeModel.ApplyFiltersAsync();
                Assert.True(homeModel.ThumbnailJpegsOnly);
                Assert.Equal(fileId, Assert.Single(homeModel.CurrentPhotos).Id);
                Assert.Equal("Thumbnail files (thm.jpg)", Assert.Single(homeModel.ActiveFilterItems).Label);
                var thumbnailCard = Assert.Single(gallery.GetVisualDescendants().OfType<PhotoThumbnailCard>());
                Assert.Equal("160 × 120 px", thumbnailCard.FindControl<TextBlock>("ResolutionTextBlock")!.Text);
            }
            finally { window.Close(); }

            var photoItem = Assert.Single(homePage.PhotoItems);
            photoItem.OpenCommand.Execute(null);

            Assert.Equal(fileId, openedPhoto?.Id);
            Assert.Equal(fileId, homePage.SelectedPhoto?.Id);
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

    [AvaloniaFact]
    public async Task Edit_page_shows_video_preview_action_for_supported_video()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-ui-video-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(root);

        try
        {
            var fileId = Guid.NewGuid();
            var videoPath = Path.Combine(root, "clip.mp4");
            var thumbnailPath = Path.Combine(root, "clip-thumbnail.jpg");
            await File.WriteAllBytesAsync(videoPath, new byte[]
            {
                0x00, 0x00, 0x00, 0x18,
                0x66, 0x74, 0x79, 0x70,
                0x69, 0x73, 0x6f, 0x6d
            });
            WriteTestImage(thumbnailPath);
            await using (var dbContext = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await dbContext.Database.MigrateAsync();
                dbContext.ArchiveFiles.Add(new ArchiveFile
                {
                    Id = fileId,
                    OriginalPath = videoPath,
                    CurrentPath = videoPath,
                    OriginalFileName = "clip.mp4",
                    Extension = ".mp4",
                    FileSizeBytes = 12,
                    Sha256Hash = "video-hash",
                    MediaKind = MediaKind.SupportedVideo,
                    Status = ArchiveFileStatus.Processed,
                    ThumbnailPath = thumbnailPath,
                    ThumbnailStatus = ThumbnailStatus.Generated
                });
                dbContext.PhotoMetadata.Add(new PhotoMetadata
                {
                    ArchiveFileId = fileId,
                    InferredTakenDate = new DateTimeOffset(2020, 1, 2, 3, 4, 0, TimeSpan.Zero),
                    DateConfidence = DateConfidence.Medium
                });
                await dbContext.SaveChangesAsync();
            }

            var repository = new PhotoReviewRepository(databasePath);
            var photo = Assert.Single((await repository.GetPhotoPageAsync(new ReviewFilter(), 1, 10)).Photos);
            var editPage = new EditPage(repository, photo, [photo], _ => { }, () => Task.CompletedTask);

            await editPage.InitializeAsync();

            Assert.IsType<VideoPlayerControl>(GetNamedControl<ContentControl>(editPage, "PreviewContent")?.Content);
            Assert.Contains("Video player", GetTextBlocks(editPage).Select(textBlock => textBlock.Text));
            Assert.Contains("Play", GetButtons(editPage).Select(button => button.Content));
            Assert.DoesNotContain("Pause", GetButtons(editPage).Select(button => button.Content));
            Assert.DoesNotContain("Stop", GetButtons(editPage).Select(button => button.Content));
            Assert.Contains("00:00 / --:--", GetTextBlocks(editPage).Select(textBlock => textBlock.Text));
            Assert.NotEmpty(GetSliders(editPage));
            Assert.NotEmpty(GetImages(editPage));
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

    private static TControl GetNamedControl<TControl>(Control root, string name)
        where TControl : Control
    {
        return Assert.IsType<TControl>(root.FindControl<TControl>(name));
    }

    private static IReadOnlyList<TextBlock> GetTextBlocks(Control control)
    {
        var result = new List<TextBlock>();
        CollectTextBlocks(control, result);
        return result;
    }

    private static IReadOnlyList<Button> GetButtons(Control control)
    {
        var result = new List<Button>();
        CollectButtons(control, result);
        return result;
    }

    private static IReadOnlyList<Image> GetImages(Control control)
    {
        var result = new List<Image>();
        CollectImages(control, result);
        return result;
    }

    private static IReadOnlyList<Slider> GetSliders(Control control)
    {
        var result = new List<Slider>();
        CollectSliders(control, result);
        return result;
    }

    private static IReadOnlyList<ListBox> GetListBoxes(Control control)
    {
        var result = new List<ListBox>();
        CollectListBoxes(control, result);
        return result;
    }

    private static void CollectButtons(Control control, List<Button> result)
    {
        if (control is Button button)
        {
            result.Add(button);
        }

        switch (control)
        {
            case Panel panel:
                foreach (var child in panel.Children.OfType<Control>())
                {
                    CollectButtons(child, result);
                }

                break;
            case ContentControl { Content: Control content }:
                CollectButtons(content, result);
                break;
            case Decorator { Child: Control child }:
                CollectButtons(child, result);
                break;
        }
    }

    private static void CollectImages(Control control, List<Image> result)
    {
        if (control is Image image)
        {
            result.Add(image);
        }

        switch (control)
        {
            case Panel panel:
                foreach (var child in panel.Children.OfType<Control>())
                {
                    CollectImages(child, result);
                }

                break;
            case ContentControl { Content: Control content }:
                CollectImages(content, result);
                break;
            case Decorator { Child: Control child }:
                CollectImages(child, result);
                break;
        }
    }

    private static void CollectSliders(Control control, List<Slider> result)
    {
        if (control is Slider slider)
        {
            result.Add(slider);
        }

        switch (control)
        {
            case Panel panel:
                foreach (var child in panel.Children.OfType<Control>())
                {
                    CollectSliders(child, result);
                }

                break;
            case ContentControl { Content: Control content }:
                CollectSliders(content, result);
                break;
            case Decorator { Child: Control child }:
                CollectSliders(child, result);
                break;
        }
    }

    private static void CollectListBoxes(Control control, List<ListBox> result)
    {
        if (control is ListBox listBox)
        {
            result.Add(listBox);
        }

        switch (control)
        {
            case Panel panel:
                foreach (var child in panel.Children.OfType<Control>())
                {
                    CollectListBoxes(child, result);
                }

                break;
            case ContentControl { Content: Control content }:
                CollectListBoxes(content, result);
                break;
            case Decorator { Child: Control child }:
                CollectListBoxes(child, result);
                break;
        }
    }

    private static void CollectTextBlocks(Control control, List<TextBlock> result)
    {
        if (control is TextBlock textBlock)
        {
            result.Add(textBlock);
        }

        switch (control)
        {
            case Panel panel:
                foreach (var child in panel.Children.OfType<Control>())
                {
                    CollectTextBlocks(child, result);
                }

                break;
            case ContentControl { Content: Control content }:
                CollectTextBlocks(content, result);
                break;
            case Decorator { Child: Control child }:
                CollectTextBlocks(child, result);
                break;
        }
    }

    private static void WriteTestImage(string path)
    {
        using var bitmap = new SKBitmap(8, 8);
        bitmap.Erase(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality: 90);
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }
}
