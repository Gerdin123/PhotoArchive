using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.Headless.XUnit;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Localization;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.IntegrationTests;

[CollectionDefinition("Language switching", DisableParallelization = true)]
public sealed class LanguageSwitchingCollection;

[Collection("Language switching")]
public sealed class LocalizationViewTests
{
    [AvaloniaFact]
    public async Task Open_archive_views_switch_in_place_preserving_edits_filters_and_database()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-language-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var language = LanguageStore.Current;
        var previousLanguage = language.Language;
        language.SetLanguage("en");
        var databasePath = Path.Combine(root, "archive.db");
        try
        {
            var id = Guid.NewGuid();
            await using (var context = PhotoArchiveDbContextFactory.Create(databasePath))
            {
                await context.Database.MigrateAsync();
                context.ArchiveFiles.Add(new ArchiveFile
                {
                    Id = id, OriginalPath = Path.Combine(root, "Home.jpg"), OriginalFileName = "Home.jpg",
                    Extension = ".jpg", MediaKind = MediaKind.SupportedImage, Status = ArchiveFileStatus.Processed
                });
                context.PhotoMetadata.Add(new PhotoMetadata { ArchiveFileId = id, Title = "Home", DateConfidence = DateConfidence.Low });
                await context.SaveChangesAsync();
            }
            var repository = new PhotoReviewRepository(databasePath);
            var home = new HomePage(repository, _ => { }, _ => { }, _ => Task.CompletedTask);
            await home.InitializeAsync();
            var homeModel = Assert.IsType<HomePageViewModel>(home.DataContext);
            var photo = Assert.Single(home.CurrentPhotos);
            var edit = new EditPage(repository, photo, home.CurrentPhotos, _ => { }, () => Task.CompletedTask);
            await edit.InitializeAsync();
            var editModel = Assert.IsType<EditPageViewModel>(edit.DataContext);
            editModel.TitleText = "Home (unsaved)";
            editModel.TagNameText = "Place";
            homeModel.SearchText = "Home";
            homeModel.SelectedMediaTypeOption = "Images only";
            var sort = homeModel.SortOptions.Single(item => item.Mode == ReviewSortMode.FileName);
            homeModel.SelectedSortModeOption = sort;
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            var databaseBefore = await File.ReadAllBytesAsync(databasePath);
            var settingsStore = new DirectorySetupSettingsStore(Path.Combine(root, "settings.json"));
            var setup = new SetupPage(databasePath, _ => Task.CompletedTask, _ => { }, settingsStore);
            var setupPicker = setup.FindControl<LanguagePicker>("SetupLanguagePicker")!;
            var pickerModel = Assert.IsType<LanguageSettingsViewModel>(setupPicker.DataContext);

            pickerModel.Selected = pickerModel.Options.Single(option => option.Code == "sv");
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(All<TextBlock>(setup), block => block.Text == "Originalmapp");
            Assert.Contains(All<Button>(setup), button => Equals(button.Content, "Starta"));
            Assert.Contains(All<TextBlock>(home), block => block.Text == "Aktiva filter");
            Assert.Contains(All<TextBlock>(home), block => block.Text == "Sida 1 av 1");
            Assert.Contains(All<Button>(edit), button => Equals(button.Content, "Spara titel"));
            Assert.Contains(All<TextBlock>(edit), block => block.Text?.Contains("Titel: Home", StringComparison.Ordinal) == true);
            Assert.Equal("Home (unsaved)", editModel.TitleText);
            Assert.Equal("Place", editModel.TagNameText);
            Assert.Equal("Home", homeModel.SearchText);
            Assert.Equal("Images only", homeModel.SelectedMediaTypeOption);
            Assert.Same(sort, homeModel.SelectedSortModeOption);
            Assert.Same(photo, Assert.Single(home.CurrentPhotos));
            Assert.Equal(databaseBefore, await File.ReadAllBytesAsync(databasePath));
            Assert.Equal("sv", settingsStore.Load().Language);

            pickerModel.Selected = pickerModel.Options[0];
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(All<Button>(edit), button => Equals(button.Content, "Save Title"));
            Assert.Contains(All<TextBlock>(home), block => block.Text == "Page 1 of 1");
        }
        finally
        {
            language.SetLanguage(previousLanguage);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void Card_status_and_inspection_controls_update_without_replacing_media_or_user_text()
    {
        var language = LanguageStore.Current;
        var previous = language.Language;
        language.SetLanguage("en");
        try
        {
            var photo = new ReviewPhoto(Guid.NewGuid(), "missing.jpg", null, "Home", MediaKind.SupportedImage,
                ArchiveFileStatus.Processed, null, null, null, DateConfidence.Low, "Home", "Place");
            var card = new PhotoThumbnailCard { Photo = photo };
            var image = card.FindControl<Image>("PreviewImage");
            var inspection = new PhotoInspectionControl("missing.jpg");

            language.SetLanguage("sv");
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("Home", card.FindControl<TextBlock>("DisplayNameTextBlock")!.Text);
            Assert.Equal("Place", card.FindControl<TextBlock>("TagsTextBlock")!.Text);
            Assert.Equal("Osäkert datum", card.FindControl<TextBlock>("BadgeTextBlock")!.Text);
            Assert.Equal("Okänt datum – Bearbetad", card.FindControl<TextBlock>("DisplayDateTextBlock")!.Text);
            Assert.Same(image, card.FindControl<Image>("PreviewImage"));
            Assert.Contains(All<Button>(inspection), button => Equals(button.Content, "Anpassa"));
        }
        finally { language.SetLanguage(previous); }
    }

    private static IEnumerable<T> All<T>(Control control) where T : Control =>
        control.GetLogicalDescendants().OfType<T>();

    [AvaloniaFact]
    public void Setup_progress_and_validation_keep_their_state_when_language_changes()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-language-progress-{Guid.NewGuid():N}");
        var language = LanguageStore.Current;
        var previous = language.Language;
        language.SetLanguage("en");
        try
        {
            var setup = new SetupPage(Path.Combine(root, "archive.db"), _ => Task.CompletedTask, _ => { },
                new DirectorySetupSettingsStore(Path.Combine(root, "settings.json")));
            var model = Assert.IsType<SetupPageViewModel>(setup.DataContext);
            model.ApplyInputFolder(root);
            model.ApplyOutputFolder(Path.Combine(root, "nested"));
            var progress = DirectorySetupProgress.Create("Analyzing", "Analyzed 2 of 4: Home.jpg", 4, 2, 4,
                DateTimeOffset.UtcNow.AddSeconds(-5));
            typeof(SetupPageViewModel).GetMethod("ReportProgress", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(model, [progress]);
            var percent = model.CurrentPercentage;

            language.SetLanguage("sv");
            Dispatcher.UIThread.RunJobs();

            Assert.True(model.HasOutputPathError);
            Assert.Equal(percent, model.CurrentPercentage);
            Assert.Equal("Analyzing", model.CurrentPhase);
            Assert.Contains(All<TextBlock>(setup), block => block.Text == "Analyserar");
            Assert.Contains(All<TextBlock>(setup), block => block.Text?.StartsWith("Analyserade 2 av 4: Home.jpg", StringComparison.Ordinal) == true);
            Assert.Contains(All<TextBlock>(setup), block => block.Text == "Utmatningsmappen ligger inuti originalmappen.");
            Assert.Equal(Path.Combine(root, "nested"), model.OutputRoot);
        }
        finally { language.SetLanguage(previous); }
    }
}
