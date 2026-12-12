using PhotoArchive.App.Diagnostics;
using System.Collections.ObjectModel;
using System.Windows.Input;
using PhotoArchive.Infrastructure.Manifest;

namespace PhotoArchive.App.Review;

public sealed class SetupPageViewModel : ObservableViewModel
{
    private const string UnknownMetric = "-";
    private const double AnalyzeWeight = 0.25;
    private const double MinimumCopyWeight = 0.08;
    private const double MaximumCopyWeight = 0.30;
    private const double CopyWeightPerAverageMegabyte = 0.04;

    public static readonly string[] ProgressPhases =
    [
        "Force clean",
        "Preparing",
        "Scanning",
        "Analyzing",
        "Planning",
        "Writing manifest",
        "Copying",
        "Importing",
        "Thumbnails",
        "Writing final manifest"
    ];

    private readonly DirectorySetupSettingsStore settingsStore;
    private readonly Func<DirectorySetupService>? serviceFactory;
    private readonly Func<DirectorySetupResult, Task> openedAsync;
    private readonly Action<string> setStatus;
    private string? inputRoot;
    private string? outputRoot;
    private string? databasePath;
    private bool forceClean;
    private PreprocessorEngine preprocessorEngine = RustCliPreprocessorRunner.DefaultEngine;
    private bool isSelectionVisible = true;
    private bool isProgressVisible;
    private bool isSummaryVisible;
    private bool isErrorVisible;
    private string currentProgressText = "Waiting to start...";
    private string currentPhase = "Waiting";
    private string currentDetail = "Waiting to start...";
    private string currentPercentText = "0%";
    private double currentPercentage;
    private double approvedProgressFloor;
    private string totalFilesText = UnknownMetric;
    private string totalBytesText = UnknownMetric;
    private string elapsedText = "00:00";
    private string etaText = "Unknown";
    private string errorMessage = string.Empty;
    private string failurePhase = "Setup";
    private string failureDetail = string.Empty;
    private DirectorySetupResult? summary;
    private PreprocessingPreview? planPreview;
    private TaskCompletionSource<bool>? pendingPlanApproval;
    private CancellationTokenSource? activeRun;

    public SetupPageViewModel(
        string databasePath,
        DirectorySetupSettingsStore? settingsStore = null,
        Func<DirectorySetupService>? serviceFactory = null,
        Func<DirectorySetupResult, Task>? openedAsync = null,
        Action<string>? setStatus = null)
    {
        this.settingsStore = settingsStore ?? DirectorySetupSettingsStore.Default;
        this.serviceFactory = serviceFactory;
        this.openedAsync = openedAsync ?? (_ => Task.CompletedTask);
        this.setStatus = setStatus ?? (_ => { });
        StartCommand = new AsyncRelayCommand(_ => CheckOrStartAsync());
        ApprovePlanCommand = new RelayCommand(_ => ResolvePlanApproval(approved: true));
        DeclinePlanCommand = new RelayCommand(_ => ResolvePlanApproval(approved: false));
        CancelPreprocessingCommand = new RelayCommand(_ => CancelPreprocessing());
        OpenHomeCommand = new AsyncRelayCommand(async _ =>
        {
            if (CompletedResult is not null)
            {
                await this.openedAsync(CompletedResult);
            }
        });
        BackToFoldersCommand = new RelayCommand(_ => ShowSelectionStage());
        BrowseInputFolderCommand = new RelayCommand(_ => { });
        BrowseOutputFolderCommand = new RelayCommand(_ => { });
        ChooseDatabasePathCommand = new RelayCommand(_ => { });
        ProgressItems = new ObservableCollection<SetupProgressItem>(
            ProgressPhases.Select(phase => new SetupProgressItem(phase)));
        LoadInitialPaths(databasePath);
    }

    public string? InputRoot
    {
        get => inputRoot;
        set
        {
            if (SetProperty(ref inputRoot, value))
            {
                OnPropertyChanged(nameof(SummaryOriginalFolder));
                OnPropertyChanged(nameof(SummaryOriginalFolderPath));
                OnPathValidationChanged();
            }
        }
    }

    public string? OutputRoot
    {
        get => outputRoot;
        set
        {
            try
            {
                ApplyOutputFolder(value ?? string.Empty);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                SetProperty(ref outputRoot, value, nameof(OutputRoot));
                OnPathValidationChanged();
            }
        }
    }

    public string? DatabasePath
    {
        get => databasePath;
        set
        {
            if (SetProperty(ref databasePath, value))
            {
                OnPropertyChanged(nameof(SummaryDatabasePathValue));
                OnPathValidationChanged();
            }
        }
    }

    public bool ForceClean
    {
        get => forceClean;
        set { if (SetProperty(ref forceClean, value)) OnPathValidationChanged(); }
    }

    public PreprocessorEngine PreprocessorEngine
    {
        get => preprocessorEngine;
        set
        {
            if (SetProperty(ref preprocessorEngine, value))
            {
                OnPropertyChanged(nameof(PreprocessorSelectedIndex));
                OnPropertyChanged(nameof(StartAction));
                OnPropertyChanged(nameof(SummaryPreprocessor));
            }
        }
    }

    public int PreprocessorSelectedIndex
    {
        get => (int)PreprocessorEngine;
        set
        {
            var engine = value switch
            {
                1 => PreprocessorEngine.CSharpCli,
                2 => PreprocessorEngine.RustCli,
                3 => PreprocessorEngine.RustGrouped,
                4 => PreprocessorEngine.RustQueued,
                _ => PreprocessorEngine.CSharpInProcess
            };
            PreprocessorEngine = engine;
            OnPropertyChanged();
        }
    }

    public DirectorySetupResult? CompletedResult { get; private set; }
    public ObservableCollection<SetupProgressItem> ProgressItems { get; }
    private string? checkedDatabase;
    private long pathRevision;
    private bool archiveExists;
    private string checkError = string.Empty;

    public string StartAction => checkedDatabase is null ? "Check archive"
        : archiveExists && !ForceClean ? "Open archive" : DirectRustRun ? (ForceClean ? "Rebuild archive" : "Start copying") : "Preview copy";

    private bool DirectRustRun => PreprocessorEngine is PreprocessorEngine.RustCli or PreprocessorEngine.RustGrouped or PreprocessorEngine.RustQueued;
    public string CheckError { get => checkError; private set => SetProperty(ref checkError, value); }
    public string RebuildFolders => string.Join(Environment.NewLine, ForceCleanBackup.ManagedDirectories.Select(name => Path.Combine(OutputRoot ?? string.Empty, name)));

    private async Task CheckOrStartAsync()
    {
        if (checkedDatabase is not null)
        {
            await OpenOrPreprocessWithUiStateAsync();
            return;
        }
        CheckError = string.Empty;
        if (HasOutputPathError) return;
        if (string.IsNullOrWhiteSpace(DatabasePath))
        {
            CheckError = "Choose a database path.";
            return;
        }
        var database = DatabasePath;
        var revision = pathRevision;
        try
        {
            var path = Path.GetFullPath(database);
            var exists = await Task.Run(async () => await DirectorySetupService.GetExistingFileCountAsync(path, CancellationToken.None) > 0);
            if (revision != pathRevision) return;
            archiveExists = exists;
            checkedDatabase = database;
            OnPropertyChanged(nameof(StartAction));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (revision == pathRevision) CheckError = "The database could not be read. Check the path and permissions or choose another database.";
        }
    }

    public IReadOnlyList<PlanCopyRow> PlanCopyRows { get; private set; } = [];

    public sealed record PlanCopyRow(string SourcePath, string PlannedDestination)
    {
        public string PlannedName => Path.GetFileName(PlannedDestination);
        public bool HasChangedName => !string.Equals(Path.GetFileName(SourcePath), PlannedName, StringComparison.OrdinalIgnoreCase);
    }

    public string? PlanOutputRoot => planPreview?.Manifest.OutputRoot;
    public string PlanCopyCount => $"{PlanFiles?.Count(file => !string.IsNullOrWhiteSpace(file.PlannedDestination)) ?? 0} planned copies";

    public ICommand StartCommand { get; }
    public ICommand ApprovePlanCommand { get; }
    public ICommand DeclinePlanCommand { get; }
    public ICommand CancelPreprocessingCommand { get; }
    public bool CanCancelPreprocessing => activeRun is { IsCancellationRequested: false };
    public bool IsPlanApprovalVisible => planPreview is not null;
    public string? PlanManifestPath => planPreview?.ManifestPath;
    public IReadOnlyList<ManifestFileRecord>? PlanFiles => planPreview?.Manifest.Files;
    public string PlanReviewText => planPreview?.ReplacingArchive == true ? SetupPlanText.ReviewReplacement : SetupPlanText.Review;
    public ICommand OpenHomeCommand { get; }
    public ICommand BackToFoldersCommand { get; }
    public ICommand BrowseInputFolderCommand { get; set; }
    public ICommand BrowseOutputFolderCommand { get; set; }
    public ICommand ChooseDatabasePathCommand { get; set; }

    public string LogDirectoryText => $"Logs: {AppLog.Current.LogDirectory}";
    public IReadOnlyList<string> PreprocessorOptions { get; } =
    [
        "C# in-process (parallel)",
        "C# CLI",
        "Rust A (original)",
        "Rust B (8 files per call)",
        "Rust C (8 files per call, queues)"
    ];

    public bool IsSelectionVisible
    {
        get => isSelectionVisible;
        private set => SetProperty(ref isSelectionVisible, value);
    }

    public bool IsProgressVisible
    {
        get => isProgressVisible;
        private set => SetProperty(ref isProgressVisible, value);
    }

    public bool IsSummaryVisible
    {
        get => isSummaryVisible;
        private set => SetProperty(ref isSummaryVisible, value);
    }

    public bool IsErrorVisible
    {
        get => isErrorVisible;
        private set => SetProperty(ref isErrorVisible, value);
    }

    public string CurrentProgressText
    {
        get => currentProgressText;
        private set => SetProperty(ref currentProgressText, value);
    }

    public string CurrentPhase
    {
        get => currentPhase;
        private set => SetProperty(ref currentPhase, value);
    }

    public string CurrentDetail
    {
        get => currentDetail;
        private set => SetProperty(ref currentDetail, value);
    }

    public string CurrentPercentText
    {
        get => currentPercentText;
        private set => SetProperty(ref currentPercentText, value);
    }

    public double CurrentPercentage
    {
        get => currentPercentage;
        private set => SetProperty(ref currentPercentage, value);
    }

    public string TotalFilesText
    {
        get => totalFilesText;
        private set => SetProperty(ref totalFilesText, value);
    }

    public string TotalBytesText
    {
        get => totalBytesText;
        private set => SetProperty(ref totalBytesText, value);
    }

    public string ElapsedText
    {
        get => elapsedText;
        private set => SetProperty(ref elapsedText, value);
    }

    public string EtaText
    {
        get => etaText;
        private set => SetProperty(ref etaText, value);
    }

    public string ErrorMessage
    {
        get => errorMessage;
        private set => SetProperty(ref errorMessage, value);
    }

    public string FailurePhase
    {
        get => failurePhase;
        private set => SetProperty(ref failurePhase, value);
    }

    public string FailureDetail
    {
        get => failureDetail;
        private set => SetProperty(ref failureDetail, value);
    }

    public bool HasOutputPathError => !string.IsNullOrWhiteSpace(OutputPathErrorDetail);
    public string OutputPathErrorTitle => "Cleaned output folder is inside the original folder.";
    public string OutputPathErrorDetail
    {
        get
        {
            if (string.IsNullOrWhiteSpace(InputRoot) || string.IsNullOrWhiteSpace(OutputRoot))
            {
                return string.Empty;
            }

            try
            {
                if (!IsSameOrSubPathOf(OutputRoot, InputRoot))
                {
                    return string.Empty;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return string.Empty;
            }

            var sibling = Path.GetFileName(Path.TrimEndingDirectorySeparator(InputRoot)) + "-cleaned";
            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(InputRoot));
            var suggestion = string.IsNullOrWhiteSpace(parent)
                ? sibling
                : Path.Combine(parent, sibling);
            return $"Choose a sibling folder such as {suggestion} so preprocessing cannot mix source files with managed archive output.";
        }
    }

    public DirectorySetupResult? Summary
    {
        get => summary;
        private set
        {
            if (SetProperty(ref summary, value))
            {
                OnPropertyChanged(nameof(SummaryMessage));
                OnPropertyChanged(nameof(SummarySupportedMedia));
                OnPropertyChanged(nameof(SummaryDuplicates));
                OnPropertyChanged(nameof(SummaryUnsupported));
                OnPropertyChanged(nameof(SummaryElapsed));
                OnPropertyChanged(nameof(SummaryOriginalFolder));
                OnPropertyChanged(nameof(SummaryOutputFolder));
                OnPropertyChanged(nameof(SummaryDatabasePath));
                OnPropertyChanged(nameof(SummaryLogDirectory));
                OnPropertyChanged(nameof(SummaryTotalFiles));
                OnPropertyChanged(nameof(SummaryTotalBytes));
                OnPropertyChanged(nameof(SummaryElapsedMetric));
                OnPropertyChanged(nameof(SummaryImages));
                OnPropertyChanged(nameof(SummaryVideos));
                OnPropertyChanged(nameof(SummaryDuplicateCount));
                OnPropertyChanged(nameof(SummaryUnsupportedCount));
                OnPropertyChanged(nameof(SummaryPreprocessor));
                OnPropertyChanged(nameof(SummaryOriginalFolderPath));
                OnPropertyChanged(nameof(SummaryOutputFolderPath));
                OnPropertyChanged(nameof(SummaryDatabasePathValue));
            }
        }
    }

    public string SummaryMessage => Summary?.Message ?? string.Empty;
    public string SummaryTotalFiles => (Summary?.FileCount ?? 0).ToString();
    public string SummaryTotalBytes => FormatBytes(Summary?.TotalBytes ?? 0);
    public string SummaryElapsedMetric => FormatDuration(Summary?.Elapsed ?? TimeSpan.Zero);
    public string SummaryImages => (Summary?.Images ?? 0).ToString();
    public string SummaryVideos => (Summary?.Videos ?? 0).ToString();
    public string SummaryDuplicateCount => (Summary?.Duplicates ?? 0).ToString();
    public string SummaryUnsupportedCount => (Summary?.UnsupportedFiles ?? 0).ToString();
    public string SummaryPreprocessor => PreprocessorOptions[PreprocessorSelectedIndex];
    public string SummaryOriginalFolderPath => InputRoot ?? string.Empty;
    public string SummaryOutputFolderPath => Summary?.OutputRoot ?? string.Empty;
    public string SummaryDatabasePathValue => Summary?.DatabasePath ?? string.Empty;
    public string SummarySupportedMedia => $"Supported media: {Summary?.ImagesLeft ?? 0}";
    public string SummaryDuplicates => $"Duplicates: {Summary?.Duplicates ?? 0}";
    public string SummaryUnsupported => $"Unsupported files: {Summary?.UnsupportedFiles ?? 0}";
    public string SummaryElapsed => $"Total time: {FormatDuration(Summary?.Elapsed ?? TimeSpan.Zero)}";
    public string SummaryOriginalFolder => $"Original folder: {InputRoot}";
    public string SummaryOutputFolder => $"Cleaned output folder: {Summary?.OutputRoot ?? string.Empty}";
    public string SummaryDatabasePath => $"SQLite database: {Summary?.DatabasePath ?? string.Empty}";
    public string SummaryLogDirectory => $"Logs: {AppLog.Current.LogDirectory}";

    public void ApplyInputFolder(string selectedPath)
    {
        var defaults = DirectorySetupDefaults.FromInputRoot(selectedPath);
        InputRoot = defaults.InputRoot;
        OutputRoot = defaults.OutputRoot;
        DatabasePath = defaults.DatabasePath;
    }

    public void ApplyOutputFolder(string selectedPath)
    {
        var previousOutputPath = OutputRoot;
        var fullOutputPath = Path.GetFullPath(selectedPath);
        SetProperty(ref outputRoot, fullOutputPath, nameof(OutputRoot));
        OnPropertyChanged(nameof(SummaryOutputFolderPath));
        if (string.IsNullOrWhiteSpace(DatabasePath)
            || IsFallbackDatabasePath(DatabasePath)
            || IsDatabaseUnderOutput(DatabasePath, previousOutputPath))
        {
            DatabasePath = Path.Combine(fullOutputPath, DirectorySetupDefaults.DatabaseFileName);
        }

        OnPathValidationChanged();
    }

    public void ApplyDatabasePath(string selectedPath)
    {
        DatabasePath = Path.GetFullPath(selectedPath);
    }

    public void ApplyManualSelection(
        string? inputRoot,
        string? outputRoot,
        string? databasePath,
        bool forceClean,
        PreprocessorEngine preprocessorEngine)
    {
        var previousOutputPath = OutputRoot;
        var databaseWasOutputDefault = string.IsNullOrWhiteSpace(databasePath)
            || IsFallbackDatabasePath(databasePath)
            || IsDatabaseUnderOutput(databasePath, previousOutputPath);

        InputRoot = NormalizePath(inputRoot);
        OutputRoot = NormalizePath(outputRoot);
        DatabasePath = databaseWasOutputDefault && !string.IsNullOrWhiteSpace(OutputRoot)
            ? Path.Combine(OutputRoot, DirectorySetupDefaults.DatabaseFileName)
            : NormalizePath(databasePath);
        ForceClean = forceClean;
        PreprocessorEngine = preprocessorEngine;
        OnPathValidationChanged();
    }

    public async Task<DirectorySetupResult> OpenOrPreprocessAsync(
        IProgress<DirectorySetupProgress> progress,
        Func<PreprocessingPreview, CancellationToken, Task<bool>>? approvePlan = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settings = settingsStore.Update(previous => previous with
        {
            InputRoot = InputRoot,
            OutputRoot = OutputRoot,
            DatabasePath = DatabasePath,
            PreprocessorEngine = PreprocessorEngine
        });

        AppLog.Current.Info(nameof(SetupPage), $"Open/preprocess requested for input '{InputRoot}', output '{OutputRoot}', database '{DatabasePath}', preprocessor '{PreprocessorEngine}'.");
        var service = serviceFactory?.Invoke() ?? new DirectorySetupService(
            externalPreprocessorTimeout: TimeSpan.FromMinutes(settings.ExternalPreprocessorTimeoutMinutes));
        var result = await service.OpenOrPreprocessAsync(
            InputRoot ?? string.Empty,
            OutputRoot ?? string.Empty,
            DatabasePath ?? DirectorySetupDefaults.GetFallbackDatabasePath(),
            progress,
            forceClean: ForceClean,
            preprocessorEngine: PreprocessorEngine,
            cancellationToken: cancellationToken,
            approvePlan: approvePlan);

        CompletedResult = result;
        return result;
    }

    public async Task OpenOrPreprocessWithUiStateAsync()
    {
        if (activeRun is not null)
        {
            return;
        }

        using var run = new CancellationTokenSource();
        activeRun = run;
        OnPropertyChanged(nameof(CanCancelPreprocessing));
        CompletedResult = null;
        try
        {
            setStatus("Opening directory...");
            ShowProgressStage();
            await Task.Yield();

            var progress = new Progress<DirectorySetupProgress>(update =>
            {
                if (ReferenceEquals(activeRun, run) && !run.IsCancellationRequested && pendingPlanApproval is null)
                {
                    ReportProgress(update);
                }
            });
            IProgress<(PreprocessingPreview Plan, TaskCompletionSource<bool> Response)> approval =
                new Progress<(PreprocessingPreview Plan, TaskCompletionSource<bool> Response)>(request =>
            {
                if (ReferenceEquals(activeRun, run) && !run.IsCancellationRequested)
                {
                    pendingPlanApproval = request.Response;
                    IsProgressVisible = false;
                    SetPlanPreview(request.Plan);
                }
            });
            var result = await Task.Run(() => OpenOrPreprocessAsync(progress, DirectRustRun ? null : (preview, cancellationToken) =>
            {
                var response = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                approval.Report((preview, response));
                return response.Task.WaitAsync(cancellationToken);
            }, run.Token), run.Token);

            setStatus($"{result.Message} {result.FileCount} file(s).");
            ShowSummaryStage(result);
        }
        catch (OperationCanceledException)
        {
            setStatus(SetupPlanText.Cancelled);
            ShowSelectionStage();
        }
        catch (Exception ex)
        {
            AppLog.Current.Error(nameof(SetupPage), "Open/preprocess failed.", ex);
            setStatus(ex.Message);
            ShowErrorStage(ex);
        }
        finally
        {
            pendingPlanApproval = null;
            SetPlanPreview(null);
            activeRun = null;
            OnPropertyChanged(nameof(CanCancelPreprocessing));
        }
    }

    public void CancelPreprocessing()
    {
        activeRun?.Cancel();
        OnPropertyChanged(nameof(CanCancelPreprocessing));
    }

    private void ResolvePlanApproval(bool approved)
    {
        var pending = pendingPlanApproval;
        if (pending is null)
        {
            return;
        }

        pendingPlanApproval = null;
        if (approved)
            approvedProgressFloor = CurrentPercentage;
        SetPlanPreview(null);
        IsProgressVisible = approved;
        pending.TrySetResult(approved);
    }

    private void SetPlanPreview(PreprocessingPreview? preview)
    {
        planPreview = preview;
        PlanCopyRows = preview?.Manifest.Files.Select(file => new PlanCopyRow(file.SourcePath, file.PlannedDestination)).ToArray() ?? [];
        OnPropertyChanged(nameof(PlanCopyRows));
        OnPropertyChanged(nameof(IsPlanApprovalVisible));
        OnPropertyChanged(nameof(PlanManifestPath));
        OnPropertyChanged(nameof(PlanFiles));
        OnPropertyChanged(nameof(PlanOutputRoot));
        OnPropertyChanged(nameof(PlanCopyCount));
        OnPropertyChanged(nameof(PlanReviewText));
    }

    private void ShowSelectionStage()
    {
        IsSelectionVisible = true;
        IsProgressVisible = false;
        IsSummaryVisible = false;
        IsErrorVisible = false;
    }

    private void ShowProgressStage()
    {
        approvedProgressFloor = 0;
        CurrentProgressText = "Waiting to start...";
        CurrentPhase = "Waiting";
        CurrentDetail = "Waiting to start...";
        CurrentPercentage = 0;
        CurrentPercentText = "0%";
        TotalFilesText = UnknownMetric;
        TotalBytesText = UnknownMetric;
        ElapsedText = "00:00";
        EtaText = "Unknown";
        foreach (var progressItem in ProgressItems)
        {
            progressItem.Reset();
        }

        IsSelectionVisible = false;
        IsProgressVisible = true;
        IsSummaryVisible = false;
        IsErrorVisible = false;
    }

    private void ShowSummaryStage(DirectorySetupResult result)
    {
        Summary = result;
        TotalFilesText = result.FileCount.ToString();
        TotalBytesText = FormatBytes(result.TotalBytes);
        ElapsedText = FormatDuration(result.Elapsed);
        EtaText = "00:00";
        CurrentPercentage = 100;
        CurrentPercentText = "100%";
        CurrentPhase = "Complete";
        CurrentDetail = result.Message;
        foreach (var progressItem in ProgressItems)
        {
            if (progressItem.State is not SetupProgressState.Failed)
            {
                progressItem.State = SetupProgressState.Done;
            }
        }

        IsSelectionVisible = false;
        IsProgressVisible = false;
        IsSummaryVisible = true;
        IsErrorVisible = false;
    }

    public void ShowErrorStage(Exception exception)
    {
        ErrorMessage = exception.Message;
        FailurePhase = CurrentPhase;
        FailureDetail = string.IsNullOrWhiteSpace(CurrentDetail) ? exception.Message : CurrentDetail;
        MarkFailedPhase(FailurePhase, exception.Message);
        IsSelectionVisible = false;
        IsProgressVisible = false;
        IsSummaryVisible = false;
        IsErrorVisible = true;
    }

    private void ReportProgress(DirectorySetupProgress progress)
    {
        var totalText = progress.TotalFiles?.ToString() ?? "?";
        var totalFiles = progress.TotalFiles ?? progress.FilesFound;
        // Rechecking the approved sources reports scan and analysis again.
        var overallPercentage = Math.Max(approvedProgressFloor, CalculateOverallPercentage(progress));
        var overallEta = EstimateOverallRemaining(progress.Elapsed, overallPercentage);
        CurrentPhase = progress.Phase;
        CurrentDetail = progress.Message;
        CurrentPercentage = overallPercentage;
        CurrentPercentText = $"{overallPercentage:0}%";
        TotalFilesText = totalFiles > 0 ? totalFiles.ToString() : UnknownMetric;
        TotalBytesText = progress.TotalBytes is > 0 ? FormatBytes(progress.TotalBytes.Value) : TotalBytesText;
        ElapsedText = FormatDuration(progress.Elapsed);
        EtaText = overallEta is null ? "Unknown" : FormatDuration(overallEta.Value);
        CurrentProgressText =
            $"{progress.Message}{Environment.NewLine}" +
            $"Files found {progress.FilesFound} | Processed: {progress.FilesProcessed}/{totalText} | Elapsed: {FormatDuration(progress.Elapsed)} | ETA: {EtaText}";
        setStatus($"{progress.Phase}: {progress.Percentage:0.0}%");

        var progressItem = ProgressItems.FirstOrDefault(item => item.Phase.Equals(progress.Phase, StringComparison.OrdinalIgnoreCase));
        progressItem?.Update(
            progress.Percentage,
            SetupProgressState.Current,
            $"{progress.Message}{Environment.NewLine}" +
            $"Progress: {progress.Percentage:0.0}% | Files found: {progress.FilesFound} | Processed: {progress.FilesProcessed}/{totalText}");
        MarkEarlierPhasesDone(progress.Phase);
    }

    private void LoadInitialPaths(string databasePath)
    {
        var settings = settingsStore.Load();
        if (!string.IsNullOrWhiteSpace(settings.InputRoot))
        {
            InputRoot = settings.InputRoot;
            OutputRoot = settings.OutputRoot;
            DatabasePath = settings.DatabasePath ?? databasePath;
            PreprocessorEngine = settings.PreprocessorEngine ?? RustCliPreprocessorRunner.DefaultEngine;
            return;
        }

        DatabasePath = databasePath;
        var initialInputRoot = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        InputRoot = initialInputRoot;
        if (!string.IsNullOrWhiteSpace(initialInputRoot))
        {
            var defaults = DirectorySetupDefaults.FromInputRoot(initialInputRoot);
            OutputRoot = defaults.OutputRoot;
            DatabasePath = defaults.DatabasePath;
        }
    }

    private static bool IsFallbackDatabasePath(string? databasePath)
    {
        return !string.IsNullOrWhiteSpace(databasePath)
            && string.Equals(
                Path.GetFullPath(databasePath),
                DirectorySetupDefaults.GetFallbackDatabasePath(),
                StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizePath(string? path)
    {
        return string.IsNullOrWhiteSpace(path) ? path : Path.GetFullPath(path);
    }

    private static bool IsDatabaseUnderOutput(string? databasePath, string? outputPath)
    {
        if (string.IsNullOrWhiteSpace(databasePath) || string.IsNullOrWhiteSpace(outputPath))
        {
            return false;
        }

        var fullDatabasePath = Path.GetFullPath(databasePath);
        var fullOutputPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputPath)) + Path.DirectorySeparatorChar;
        return fullDatabasePath.StartsWith(fullOutputPath, StringComparison.OrdinalIgnoreCase);
    }

    private void OnPathValidationChanged()
    {
        pathRevision++;
        checkedDatabase = null;
        CheckError = string.Empty;
        OnPropertyChanged(nameof(StartAction));
        OnPropertyChanged(nameof(RebuildFolders));
        OnPropertyChanged(nameof(HasOutputPathError));
        OnPropertyChanged(nameof(OutputPathErrorDetail));
    }

    private void MarkEarlierPhasesDone(string phase)
    {
        var currentIndex = Array.FindIndex(ProgressPhases, item => item.Equals(phase, StringComparison.OrdinalIgnoreCase));
        if (currentIndex < 0)
        {
            if (phase.Equals("Complete", StringComparison.OrdinalIgnoreCase) || phase.Equals("Opened", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var item in ProgressItems)
                {
                    if (item.State is not SetupProgressState.Failed)
                    {
                        item.State = SetupProgressState.Done;
                    }
                }
            }

            return;
        }

        for (var index = 0; index < ProgressItems.Count; index++)
        {
            var item = ProgressItems[index];
            if (index < currentIndex)
            {
                item.State = SetupProgressState.Done;
            }
            else if (index > currentIndex && item.State is not SetupProgressState.Done)
            {
                item.State = SetupProgressState.Pending;
            }
        }
    }

    private void MarkFailedPhase(string phase, string detail)
    {
        var progressItem = ProgressItems.FirstOrDefault(item => item.Phase.Equals(phase, StringComparison.OrdinalIgnoreCase))
            ?? ProgressItems.FirstOrDefault(item => item.State is SetupProgressState.Current);
        if (progressItem is null)
        {
            return;
        }

        progressItem.Update(progressItem.Percentage, SetupProgressState.Failed, detail);
    }

    private static double CalculateOverallPercentage(DirectorySetupProgress progress)
    {
        if (progress.Phase.Equals("Complete", StringComparison.OrdinalIgnoreCase)
            || progress.Phase.Equals("Opened", StringComparison.OrdinalIgnoreCase))
        {
            return 100;
        }

        var phaseWeights = BuildPhaseWeights(progress);
        var currentIndex = phaseWeights.FindIndex(item => item.Phase.Equals(progress.Phase, StringComparison.OrdinalIgnoreCase));
        if (currentIndex < 0)
        {
            return progress.Percentage;
        }

        var completedWeight = phaseWeights.Take(currentIndex).Sum(item => item.Weight);
        var currentPhaseWeight = phaseWeights[currentIndex].Weight;
        var currentPhaseFraction = Math.Clamp(progress.Percentage, 0, 100) / 100d;
        return Math.Clamp((completedWeight + currentPhaseWeight * currentPhaseFraction) * 100d, 0, 100);
    }

    private static TimeSpan? EstimateOverallRemaining(TimeSpan elapsed, double overallPercentage)
    {
        if (overallPercentage >= 100)
        {
            return TimeSpan.Zero;
        }

        if (overallPercentage <= 0 || elapsed <= TimeSpan.Zero)
        {
            return null;
        }

        var completedFraction = overallPercentage / 100d;
        var totalTicks = elapsed.Ticks / completedFraction;
        var remainingTicks = Math.Max(0, totalTicks - elapsed.Ticks);
        return TimeSpan.FromTicks((long)remainingTicks);
    }

    private static List<PhaseWeight> BuildPhaseWeights(DirectorySetupProgress progress)
    {
        var totalFiles = progress.TotalFiles ?? progress.FilesFound;
        var averageMegabytes = progress.TotalBytes is > 0 && totalFiles > 0
            ? progress.TotalBytes.Value / 1024d / 1024d / totalFiles
            : 1d;
        var copyWeight = Math.Clamp(
            MinimumCopyWeight + averageMegabytes * CopyWeightPerAverageMegabyte,
            MinimumCopyWeight,
            MaximumCopyWeight);
        var fixedWeights = new List<PhaseWeight>
        {
            new("Force clean", 0.003),
            new("Preparing", 0.004),
            new("Scanning", 0.008),
            new("Analyzing", AnalyzeWeight),
            new("Planning", 0.005),
            new("Writing manifest", 0.005),
            new("Copying", copyWeight),
            new("Importing", 0.005)
        };
        var thumbnailWeight = Math.Max(0.25, 1d - fixedWeights.Sum(item => item.Weight));
        fixedWeights.Add(new PhaseWeight("Thumbnails", thumbnailWeight));
        fixedWeights.Add(new PhaseWeight("Writing final manifest", 0.005));
        var totalWeight = fixedWeights.Sum(item => item.Weight);
        return fixedWeights
            .Select(item => item with { Weight = item.Weight / totalWeight })
            .ToList();
    }

    private static bool IsSameOrSubPathOf(string candidatePath, string parentPath)
    {
        var candidate = EnsureTrailingSeparator(Path.GetFullPath(candidatePath));
        var parent = EnsureTrailingSeparator(Path.GetFullPath(parentPath));
        return candidate.StartsWith(parent, StringComparison.OrdinalIgnoreCase);
    }

    private static string EnsureTrailingSeparator(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        return trimmed + Path.DirectorySeparatorChar;
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}";
        }

        return $"{duration.Minutes:00}:{duration.Seconds:00}";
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

public sealed class SetupProgressItem : ObservableViewModel
{
    private double percentage;
    private string detail = "Waiting";
    private SetupProgressState state = SetupProgressState.Pending;

    public SetupProgressItem(string phase)
    {
        Phase = phase;
    }

    public string Phase { get; }

    public double Percentage
    {
        get => percentage;
        private set => SetProperty(ref percentage, value);
    }

    public string Detail
    {
        get => detail;
        private set => SetProperty(ref detail, value);
    }

    public SetupProgressState State
    {
        get => state;
        set
        {
            if (SetProperty(ref state, value))
            {
                OnPropertyChanged(nameof(IsDone));
                OnPropertyChanged(nameof(IsCurrent));
                OnPropertyChanged(nameof(IsPending));
                OnPropertyChanged(nameof(IsFailed));
            }
        }
    }

    public bool IsDone => State is SetupProgressState.Done;
    public bool IsCurrent => State is SetupProgressState.Current;
    public bool IsPending => State is SetupProgressState.Pending;
    public bool IsFailed => State is SetupProgressState.Failed;

    public void Reset()
    {
        Percentage = 0;
        Detail = "Waiting";
        State = SetupProgressState.Pending;
    }

    public void Update(double newPercentage, SetupProgressState newState, string newDetail)
    {
        Percentage = newPercentage;
        Detail = newDetail;
        State = newPercentage >= 100 && newState is SetupProgressState.Current
            ? SetupProgressState.Done
            : newState;
    }
}

public enum SetupProgressState
{
    Pending,
    Current,
    Done,
    Failed
}

internal sealed record PhaseWeight(string Phase, double Weight);
