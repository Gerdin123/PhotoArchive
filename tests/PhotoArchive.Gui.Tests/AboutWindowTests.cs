using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Localization;
using PhotoArchive.App.Review;
using PhotoArchive.Core;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.IntegrationTests;

[Collection("Avalonia GUI")]
public sealed class AboutWindowTests
{
    [AvaloniaFact]
    public async Task About_switches_language_and_closes_without_replacing_the_open_editor_or_saving_edits()
    {
        using var fixture = await EditRedesignTests.EditFixture.CreateAsync();
        var (page, editor) = await fixture.OpenAsync();
        editor.TitleText = "Unsaved fixture title";
        var language = LanguageStore.Current;
        var previous = language.Language;
        var owner = new Window { Width = 1280, Height = 820, Content = page };
        var about = new AboutWindow();
        try
        {
            language.SetLanguage("en");
            owner.Show();
            var closed = about.ShowDialog(owner);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("About PhotoArchive", about.Title);
            Assert.NotNull(about.Icon);
            Assert.Equal(ApplicationVersion.Current, about.FindControl<TextBlock>("VersionText")!.Text);
            Assert.Contains(about.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == ProductIdentity.Publisher);
            language.SetLanguage("sv");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Om PhotoArchive", about.Title);
            Assert.Contains(about.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == "Utgivare");
            var close = about.GetLogicalDescendants().OfType<Button>().Single();
            Assert.Equal("Stäng", close.Content);
            close.Command!.Execute(null);
            await closed;
            Assert.Same(page, owner.Content);
            Assert.Equal("Unsaved fixture title", editor.TitleText);
            await using var context = PhotoArchiveDbContextFactory.Create(fixture.DatabasePath);
            var saved = await context.PhotoMetadata.SingleAsync(row => row.ArchiveFileId == fixture.PhotoId);
            Assert.NotEqual("Unsaved fixture title", saved.Title);
        }
        finally { about.Close(); owner.Close(); language.SetLanguage(previous); }
    }
}
