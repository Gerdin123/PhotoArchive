using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Localization;
using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.IntegrationTests;

[Collection("Avalonia GUI")]
public sealed class TagManagerViewTests
{
    [AvaloniaTheory]
    [InlineData(720)]
    [InlineData(1280)]
    public async Task Edit_opens_archive_manager_and_confirms_global_mutations_without_losing_unsaved_fields(int width)
    {
        using var fixture = await EditRedesignTests.EditFixture.CreateAsync();
        await fixture.Repository.AddTagAsync(fixture.PhotoId, "Family", TagType.Person);
        await fixture.Repository.AddTagAsync(fixture.PhotoId, "Gathering", TagType.Event);
        var (page, edit) = await fixture.OpenAsync();
        var window = new Window { Width = width, Height = 1100, Content = page };
        var hash = SHA256.HashData(await File.ReadAllBytesAsync(fixture.OriginalPath));
        try
        {
            window.Show();
            var preview = page.FindControl<ContentControl>("PreviewContent")!.Content;
            edit.TitleText = "Unsaved title";
            edit.DateText = "Unsaved date";
            edit.TagNameText = "Unsaved tag";
            Click(Button(page, "Manage tags"), window);
            await WaitForAsync(() => edit.IsTagManagerVisible);
            var manager = page.FindControl<TagManagerControl>("ArchiveTagManager")!;
            var model = edit.TagManager;
            manager.FindControl<ListBox>("ArchiveTagsList")!.SelectedItem = model.Tags.Single(tag => tag.Name == "Family");
            manager.FindControl<TextBox>("ArchiveTagNameTextBox")!.Text = "Relatives";
            manager.FindControl<ComboBox>("ArchiveTagTypeComboBox")!.SelectedItem = TagType.Place;
            Click(Button(manager, "Save tag"), window);
            await WaitForAsync(() => model.Feedback == "Tag updated across the archive.");
            Assert.Contains(edit.CurrentTags, tag => tag.Name == "Relatives" && tag.Tag.Type == TagType.Place);
            Assert.Equal("Unsaved title", edit.TitleText);
            Assert.Equal("Unsaved date", edit.DateText);
            Assert.Equal("Unsaved tag", edit.TagNameText);
            manager.FindControl<ComboBox>("MergeTagComboBox")!.SelectedItem = model.Tags.Single(tag => tag.Name == "Gathering");
            Click(Button(manager, "Merge tags..."), window);
            Assert.True(model.IsCrossTypeMerge);
            Assert.Equal(TagType.Event, model.ConfirmationDestinationType);
            Click(Button(manager, "Cancel tag change"), window);
            Assert.False(model.IsConfirmationVisible);
            Dispatcher.UIThread.RunJobs();
            Assert.True(Button(manager, "Merge tags...").IsFocused);
            Assert.Equal(2, model.Tags.Count);
            Click(Button(manager, "Merge tags..."), window);
            Click(Button(manager, "Merge tags"), window);
            await WaitForAsync(() => model.Feedback == "Tags merged across the archive.");
            Assert.Equal("Gathering", Assert.Single(edit.CurrentTags).Name);
            Assert.Equal(TagType.Event, Assert.Single(edit.CurrentTags).Tag.Type);
            manager.FindControl<ListBox>("ArchiveTagsList")!.SelectedItem = Assert.Single(model.Tags);
            Click(Button(manager, "Delete tag..."), window);
            Assert.True(model.IsConfirmationVisible);
            Click(Button(manager, "Confirm tag change"), window);
            await WaitForAsync(() => model.Feedback == "Tag removed from the archive.");
            Assert.Empty(edit.CurrentTags);
            Click(Button(manager, "Close tag manager"), window);
            Assert.False(edit.IsTagManagerVisible);
            Assert.Same(preview, page.FindControl<ContentControl>("PreviewContent")!.Content);
            Assert.Equal("Unsaved title", edit.TitleText);
            Assert.Equal(hash, SHA256.HashData(await File.ReadAllBytesAsync(fixture.OriginalPath)));
        }
        finally { await ClosePreviewAsync(page); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Language_switch_and_selection_changes_preserve_names_and_invalidate_pending_confirmation()
    {
        using var fixture = await EditRedesignTests.EditFixture.CreateAsync();
        await fixture.Repository.AddTagAsync(fixture.PhotoId, "Home", TagType.Custom);
        await fixture.Repository.AddTagAsync(fixture.PhotoId, "Place", TagType.Place);
        var (page, edit) = await fixture.OpenAsync();
        var window = new Window { Width = 900, Height = 1000, Content = page };
        try
        {
            window.Show();
            await edit.OpenTagManagerAsync();
            var model = edit.TagManager;
            model.SelectedTag = model.Tags.Single(tag => tag.Name == "Home");
            model.MergeTarget = model.Tags.Single(tag => tag.Name == "Place");
            model.RequestMergeCommand.Execute(null);
            Assert.True(model.IsConfirmationVisible);
            LanguageStore.Current.SetLanguage("sv");
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(page.GetLogicalDescendants().OfType<TextBlock>(), block => block.Text == "Arkivets tagghanterare");
            Assert.Contains(page.GetLogicalDescendants().OfType<TextBlock>(), block => block.Text == "Home");
            Assert.Equal("Home", model.NameText);
            model.SelectedTag = model.MergeTarget;
            Assert.False(model.IsConfirmationVisible);
            model.ConfirmChangeCommand.Execute(null);
            await using var context = PhotoArchiveDbContextFactory.Create(fixture.DatabasePath);
            Assert.Equal(2, await context.Tags.CountAsync());
            model.CloseCommand.Execute(null);
            Assert.False(edit.IsTagManagerVisible);
        }
        finally { LanguageStore.Current.SetLanguage("en"); await ClosePreviewAsync(page); window.Close(); }
    }

    private static Task ClosePreviewAsync(EditPage page) =>
        page.FindControl<ContentControl>("PreviewContent")!.Content is PhotoInspectionControl image ? image.CloseAsync() : Task.CompletedTask;

    private static Button Button(Control control, string caption) => control.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, caption));
    private static void Click(Button button, Window window)
    {
        button.BringIntoView(); Dispatcher.UIThread.RunJobs(); Assert.True(button.Focus());
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
    }
    private static async Task WaitForAsync(Func<bool> ready)
    {
        var until = DateTime.UtcNow.AddSeconds(12);
        while (!ready() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
        Assert.True(ready());
    }
}
