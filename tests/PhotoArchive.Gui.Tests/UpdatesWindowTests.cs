using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Diagnostics;
using PhotoArchive.App.Localization;
using PhotoArchive.App.Review;
using PhotoArchive.Infrastructure;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.IntegrationTests;

[Collection("Avalonia GUI")]
public sealed class UpdatesWindowTests
{
    [AvaloniaFact]
    public async Task Language_confirmation_work_deferral_and_close_preserve_the_editor_and_unsaved_changes()
    {
        using var fixture = await EditRedesignTests.EditFixture.CreateAsync();
        var (page, editor) = await fixture.OpenAsync();
        editor.TitleText = "Unsaved fixture update title";
        var language = LanguageStore.Current;
        var previous = language.Language;
        var owner = new Window { Width = 1280, Height = 820, Content = page };
        var activity = new ArchiveActivityCoordinator(new InstalledOperationGate(null), new QuietLogger());
        var service = new ReadyService();
        using var model = new UpdatesViewModel(service, activity, [], new QuietLogger());
        var window = new UpdatesWindow(model);
        try
        {
            language.SetLanguage("en");
            owner.Show();
            var closed = window.ShowDialog(owner);
            model.RequestInstall();
            Dispatcher.UIThread.RunJobs();
            Assert.True(model.IsConfirmationVisible);
            Assert.False(window.GetLogicalDescendants().OfType<ProgressBar>().Single().IsEffectivelyVisible);
            Assert.Contains(window.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == model.TargetVersion && text.IsEffectivelyVisible);
            Assert.Contains(window.GetLogicalDescendants().OfType<Button>(), button => Equals(button.Content, "Restart and install"));
            language.SetLanguage("sv");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Uppdateringar för PhotoArchive", window.Title);
            Assert.Contains(window.GetLogicalDescendants().OfType<Button>(), button => Equals(button.Content, "Starta om och installera"));
            var defer = window.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, "Inte nu"));
            Assert.True(defer.Focus());
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.False(model.IsConfirmationVisible);
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.FindControl<Button>("InstallUpdateButton")!.IsFocused);
            Assert.True(activity.TryBeginWork(out var work));
            using (work)
            {
                Dispatcher.UIThread.RunJobs();
                var install = window.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, "Installera och starta om..."));
                Assert.False(model.CanInstall);
                Assert.False(install.IsEffectivelyEnabled);
            }
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, service.Applied);
            window.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, "Stäng")).Command!.Execute(null);
            await closed;
            Assert.Same(page, owner.Content);
            Assert.Equal("Unsaved fixture update title", editor.TitleText);
            await using var context = PhotoArchiveDbContextFactory.Create(fixture.DatabasePath);
            Assert.NotEqual(editor.TitleText, (await context.PhotoMetadata.SingleAsync(row => row.ArchiveFileId == fixture.PhotoId)).Title);
        }
        finally
        {
            window.Close();
            if (page.FindControl<ContentControl>("PreviewContent")?.Content is PhotoInspectionControl image)
                await image.CloseAsync();
            owner.Close();
            language.SetLanguage(previous);
        }
    }

    internal sealed class ReadyService : IApplicationUpdateService
    {
        public bool IsInstalled => true;
        public string? PendingVersion => "1.0.0-beta.2";
        public int Applied { get; private set; }
        public Task<string?> CheckAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public Task DownloadAsync(string version, IProgress<int> progress, CancellationToken cancellationToken) => Task.CompletedTask;
        public void ApplyAndRestart(string version, string[] restartArguments) => Applied++;
    }

    internal sealed class QuietLogger : IApplicationLogger
    {
        public string LogDirectory => "fixture";
        public void Info(string source, string message) { }
        public void Warning(string source, string message) { }
        public void Error(string source, string message, Exception? exception = null) { }
    }
}
