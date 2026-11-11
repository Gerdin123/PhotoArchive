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
    public void SetupPageViewModel_progress_places_thumbnails_before_final_manifest()
    {
        Assert.True(
            Array.IndexOf(SetupPageViewModel.ProgressPhases, "Thumbnails")
            < Array.IndexOf(SetupPageViewModel.ProgressPhases, "Writing final manifest"));
    }

    [Fact]
    public void SetupPageViewModel_tracks_mockup_progress_metrics_and_failure_state_without_controls()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-progress-vm-{Guid.NewGuid():N}");
        var viewModel = new SetupPageViewModel(
            Path.Combine(root, "photoarchive.db"),
            new DirectorySetupSettingsStore(Path.Combine(root, "settings.json")));
        var startedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5);

        ReportProgress(viewModel, DirectorySetupProgress.Create(
            "Scanning",
            "Found 4 processable file(s). Skipped 0.",
            filesFound: 4,
            filesProcessed: 4,
            totalFiles: 4,
            startedAtUtc,
            totalBytes: 2048));
        ReportProgress(viewModel, DirectorySetupProgress.Create(
            "Analyzing",
            "Analyzed 2 of 4: IMG_0002.jpg",
            filesFound: 4,
            filesProcessed: 2,
            totalFiles: 4,
            startedAtUtc,
            totalBytes: 2048));

        Assert.Equal("Analyzing", viewModel.CurrentPhase);
        Assert.Equal("Analyzed 2 of 4: IMG_0002.jpg", viewModel.CurrentDetail);
        Assert.Equal("14%", viewModel.CurrentPercentText);
        Assert.InRange(viewModel.CurrentPercentage, 13, 15);
        Assert.Equal("4", viewModel.TotalFilesText);
        Assert.Equal("2 KB", viewModel.TotalBytesText);
        Assert.NotEqual("Unknown", viewModel.EtaText);
        Assert.StartsWith("Analyzed 2 of 4: IMG_0002.jpg", viewModel.CurrentProgressText);
        Assert.DoesNotContain("Analyzing:", viewModel.CurrentProgressText);
        Assert.Contains("Files found 4 | Processed: 2/4 | Elapsed:", viewModel.CurrentProgressText);
        Assert.True(viewModel.ProgressItems.Single(item => item.Phase == "Scanning").IsDone);
        var analyzingItem = viewModel.ProgressItems.Single(item => item.Phase == "Analyzing");
        Assert.True(analyzingItem.IsCurrent);
        Assert.DoesNotContain("Elapsed:", analyzingItem.Detail);
        Assert.DoesNotContain("ETA:", analyzingItem.Detail);
        Assert.True(viewModel.ProgressItems.Single(item => item.Phase == "Planning").IsPending);

        viewModel.ShowErrorStage(new InvalidOperationException("Synthetic failure."));

        Assert.True(viewModel.IsErrorVisible);
        Assert.Equal("Synthetic failure.", viewModel.ErrorMessage);
        Assert.Equal("Analyzing", viewModel.FailurePhase);
        Assert.True(viewModel.ProgressItems.Single(item => item.Phase == "Analyzing").IsFailed);
    }

    [Fact]
    public void SetupPageViewModel_eta_reserves_more_time_for_copying_when_average_file_size_is_large()
    {
        var root = Path.Combine(Path.GetTempPath(), $"photoarchive-setup-eta-vm-{Guid.NewGuid():N}");
        var smallFiles = new SetupPageViewModel(
            Path.Combine(root, "small.db"),
            new DirectorySetupSettingsStore(Path.Combine(root, "small-settings.json")));
        var largeFiles = new SetupPageViewModel(
            Path.Combine(root, "large.db"),
            new DirectorySetupSettingsStore(Path.Combine(root, "large-settings.json")));
        var startedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-2);

        ReportProgress(smallFiles, DirectorySetupProgress.Create(
            "Copying",
            "Copying and verifying files...",
            filesFound: 1000,
            filesProcessed: 500,
            totalFiles: 1000,
            startedAtUtc,
            totalBytes: 512L * 1024L * 1024L));
        ReportProgress(largeFiles, DirectorySetupProgress.Create(
            "Copying",
            "Copying and verifying files...",
            filesFound: 1000,
            filesProcessed: 500,
            totalFiles: 1000,
            startedAtUtc,
            totalBytes: 9L * 1024L * 1024L * 1024L));

        Assert.True(largeFiles.CurrentPercentage > smallFiles.CurrentPercentage);
        Assert.NotEqual(smallFiles.EtaText, largeFiles.EtaText);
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
