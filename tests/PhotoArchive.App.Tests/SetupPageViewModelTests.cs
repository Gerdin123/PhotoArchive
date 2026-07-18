using PhotoArchive.App.Review;

namespace PhotoArchive.App.Tests;

public sealed class SetupPageViewModelTests
{
    [Fact]
    public void SetupProgressItem_updates_state_flags_and_resets()
    {
        var item = new SetupProgressItem("Scanning");

        item.Update(40, SetupProgressState.Current, "Scanning files...");

        Assert.Equal(40, item.Percentage);
        Assert.Equal("Scanning files...", item.Detail);
        Assert.True(item.IsCurrent);
        Assert.False(item.IsDone);
        Assert.False(item.IsPending);
        Assert.False(item.IsFailed);

        item.Update(100, SetupProgressState.Current, "Scanning complete.");

        Assert.True(item.IsDone);
        Assert.False(item.IsCurrent);

        item.Update(100, SetupProgressState.Failed, "Scanning failed.");

        Assert.True(item.IsFailed);
        Assert.Equal("Scanning failed.", item.Detail);

        item.Reset();

        Assert.Equal(0, item.Percentage);
        Assert.Equal("Waiting", item.Detail);
        Assert.True(item.IsPending);
    }

    [Fact]
    public void SetupPageViewModel_tracks_mockup_progress_metrics_and_failure_state_without_controls()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-progress-vm-{Guid.NewGuid():N}");
        var viewModel = new SetupPageViewModel(
            Path.Combine(root, "photoarchive.db"),
            new DirectorySetupSettingsStore(Path.Combine(root, "settings.json")));

        ReportProgress(viewModel, DirectorySetupProgress.Create(
            "Scanning",
            "Found 4 processable file(s). Skipped 0.",
            filesFound: 4,
            filesProcessed: 4,
            totalFiles: 4,
            DateTimeOffset.UtcNow,
            totalBytes: 2048));
        ReportProgress(viewModel, DirectorySetupProgress.Create(
            "Analyzing",
            "Analyzed 2 of 4: IMG_0002.jpg",
            filesFound: 4,
            filesProcessed: 2,
            totalFiles: 4,
            DateTimeOffset.UtcNow,
            totalBytes: 2048));

        Assert.Equal("Analyzing", viewModel.CurrentPhase);
        Assert.Equal("Analyzed 2 of 4: IMG_0002.jpg", viewModel.CurrentDetail);
        Assert.Equal("50%", viewModel.CurrentPercentText);
        Assert.Equal(50, viewModel.CurrentPercentage);
        Assert.Equal("4", viewModel.TotalFilesText);
        Assert.Equal("2 KB", viewModel.TotalBytesText);
        Assert.True(viewModel.ProgressItems.Single(item => item.Phase == "Scanning").IsDone);
        Assert.True(viewModel.ProgressItems.Single(item => item.Phase == "Analyzing").IsCurrent);
        Assert.True(viewModel.ProgressItems.Single(item => item.Phase == "Planning").IsPending);

        viewModel.ShowErrorStage(new InvalidOperationException("Synthetic failure."));

        Assert.True(viewModel.IsErrorVisible);
        Assert.Equal("Synthetic failure.", viewModel.ErrorMessage);
        Assert.Equal("Analyzing", viewModel.FailurePhase);
        Assert.True(viewModel.ProgressItems.Single(item => item.Phase == "Analyzing").IsFailed);
    }

    [Fact]
    public void SetupPageViewModel_reports_nested_cleaned_folder_validation_inline()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-validation-vm-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "input");
        var nestedOutput = Path.Combine(input, "cleaned");
        var siblingOutput = Path.Combine(root, "input-cleaned");
        var viewModel = new SetupPageViewModel(
            Path.Combine(root, "photoarchive.db"),
            new DirectorySetupSettingsStore(Path.Combine(root, "settings.json")));

        viewModel.ApplyInputFolder(input);
        viewModel.ApplyOutputFolder(nestedOutput);

        Assert.True(viewModel.HasOutputPathError);
        Assert.Equal("Cleaned output folder is inside the original folder.", viewModel.OutputPathErrorTitle);
        Assert.Contains(siblingOutput, viewModel.OutputPathErrorDetail);

        viewModel.ApplyOutputFolder(siblingOutput);

        Assert.False(viewModel.HasOutputPathError);
        Assert.Equal(string.Empty, viewModel.OutputPathErrorDetail);
    }

    private static void ReportProgress(SetupPageViewModel viewModel, DirectorySetupProgress progress)
    {
        typeof(SetupPageViewModel)
            .GetMethod("ReportProgress", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(viewModel, [progress]);
    }
}
