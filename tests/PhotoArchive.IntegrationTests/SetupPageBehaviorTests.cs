using Avalonia.Controls;
using Microsoft.Data.Sqlite;
using PhotoArchive.App.Review;

namespace PhotoArchive.IntegrationTests;

public sealed class SetupPageBehaviorTests
{
    [Fact]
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
        Assert.Contains("3. Summary", text);
        Assert.Contains("Directory Setup Failed", text);
        Assert.Contains("Total files", text);
        Assert.Contains("Total bytes", text);
        Assert.Contains("Elapsed time", text);
        Assert.Contains("ETA", text);

        var buttons = GetButtons(setupPage).Select(button => button.Content).OfType<string>().ToArray();
        Assert.Contains("Start", buttons);
        Assert.Contains(SetupPlanText.Approve, buttons);
        Assert.Contains(SetupPlanText.Cancel, buttons);
        Assert.Contains("Open Home", buttons);
        Assert.Contains("Back to Folders", buttons);
    }

    [Fact]
    public async Task Setup_cancellation_returns_to_selection_without_copying_or_importing()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-cancel-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var database = Path.Combine(root, "archive.db");
        var source = Path.Combine(input, "20070414.txt");
        Directory.CreateDirectory(input);
        await File.WriteAllTextAsync(source, "fixture");
        try
        {
            var store = new DirectorySetupSettingsStore(Path.Combine(root, "settings.json"));
            store.Save(new DirectorySetupSettings(null, null, null, ExternalPreprocessorTimeoutMinutes: 12));
            var viewModel = new SetupPageViewModel(database, store);
            viewModel.ApplyManualSelection(input, output, database, forceClean: false, PreprocessorEngine.CSharpInProcess);
            var previewReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            viewModel.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(viewModel.IsPlanApprovalVisible) && viewModel.IsPlanApprovalVisible)
                {
                    previewReady.TrySetResult();
                }
            };
            var run = viewModel.OpenOrPreprocessWithUiStateAsync();
            await previewReady.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(viewModel.CanCancelPreprocessing);

            viewModel.CancelPreprocessingCommand.Execute(null);
            await run.WaitAsync(TimeSpan.FromSeconds(15));

            Assert.False(viewModel.CanCancelPreprocessing);
            Assert.False(viewModel.IsPlanApprovalVisible);
            Assert.True(viewModel.IsSelectionVisible);
            Assert.False(viewModel.IsErrorVisible);
            Assert.Null(viewModel.CompletedResult);
            Assert.False(File.Exists(database));
            Assert.False(Directory.Exists(Path.Combine(output, "Unsupported")));
            Assert.Equal("fixture", await File.ReadAllTextAsync(source));
            Assert.Equal(12, store.Load().ExternalPreprocessorTimeoutMinutes);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SetupPageViewModel_preprocesses_directory_and_populates_summary_metrics()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-summary-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var output = Path.Combine(root, "output");
        var databasePath = Path.Combine(root, "photoarchive.db");
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "IMG_20100102.jpg"), [0xff, 0xd8, 0xff, 0x01]);
        await File.WriteAllBytesAsync(Path.Combine(input, "VID_20100102.mp4"), MinimalMp4Header());
        var expectedBytes = Directory.EnumerateFiles(input).Sum(path => new FileInfo(path).Length);
        var statuses = new List<string>();

        try
        {
            var viewModel = new SetupPageViewModel(
                databasePath,
                new DirectorySetupSettingsStore(Path.Combine(root, "settings.json")),
                openedAsync: _ => Task.CompletedTask,
                setStatus: statuses.Add);
            viewModel.ApplyManualSelection(input, output, databasePath, forceClean: false, PreprocessorEngine.CSharpInProcess);

            var previewReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            viewModel.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(viewModel.IsPlanApprovalVisible) && viewModel.IsPlanApprovalVisible)
                {
                    previewReady.TrySetResult();
                }
            };
            var run = viewModel.OpenOrPreprocessWithUiStateAsync();
            await previewReady.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(run.IsCompleted);
            Assert.Equal(2, viewModel.PlanFiles!.Count);
            Assert.False(File.Exists(databasePath));
            Assert.False(Directory.Exists(Path.Combine(output, "Photos")));
            viewModel.ApprovePlanCommand.Execute(null);
            await run.WaitAsync(TimeSpan.FromSeconds(15));

            Assert.True(viewModel.IsSummaryVisible);
            Assert.False(viewModel.IsErrorVisible);
            Assert.NotNull(viewModel.CompletedResult);
            Assert.Equal("2", viewModel.SummaryTotalFiles);
            Assert.Equal("1", viewModel.SummaryImages);
            Assert.Equal("1", viewModel.SummaryVideos);
            Assert.Equal("0", viewModel.SummaryDuplicateCount);
            Assert.Equal("0", viewModel.SummaryUnsupportedCount);
            Assert.Equal(FormatBytes(expectedBytes), viewModel.SummaryTotalBytes);
            Assert.Equal(output, viewModel.SummaryOutputFolderPath);
            Assert.Equal(databasePath, viewModel.SummaryDatabasePathValue);
            Assert.All(viewModel.ProgressItems, item => Assert.True(item.IsDone));
            Assert.Contains(statuses, status => status.Contains("Complete:", StringComparison.Ordinal));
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

    private static byte[] MinimalMp4Header()
    {
        return
        [
            0x00, 0x00, 0x00, 0x18,
            0x66, 0x74, 0x79, 0x70,
            0x69, 0x73, 0x6f, 0x6d,
            0x00, 0x00, 0x02, 0x00,
            0x69, 0x73, 0x6f, 0x6d,
            0x69, 0x73, 0x6f, 0x32
        ];
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var size = (double)Math.Max(0, bytes);
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{size:0} {units[unit]}" : $"{size:0.#} {units[unit]}";
    }
}
