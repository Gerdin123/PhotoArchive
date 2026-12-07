using PhotoArchive.Core.Preprocessing;
using PhotoArchive.Infrastructure;
using PhotoArchive.Infrastructure.Manifest;
using PhotoArchive.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.Infrastructure.Metadata;
using PhotoArchive.Infrastructure.Thumbnails;

AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
{
    Console.Error.WriteLine($"Fatal unhandled exception. IsTerminating={eventArgs.IsTerminating}.");
    Console.Error.WriteLine(eventArgs.ExceptionObject);
};
TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
{
    Console.Error.WriteLine("Fatal unobserved task exception.");
    Console.Error.WriteLine(eventArgs.Exception);
};

if (args is ["--help"])
{
    CliOptions.PrintUsage();
    return 0;
}

if (!CliOptions.TryParse(args, out var options, out var argumentError))
{
    Console.Error.WriteLine(argumentError);
    CliOptions.PrintUsage();
    return 1;
}

using var installedOperation = InstalledOperationGate.Current.AcquireWork();

if (options.WriteMetadata)
{
    if (string.IsNullOrWhiteSpace(options.DatabasePath))
    {
        Console.Error.WriteLine("--db is required with --write-metadata.");
        return 1;
    }

    await using var metadataDbContext = PhotoArchiveDbContextFactory.Create(Path.GetFullPath(options.DatabasePath));
    await new DatabaseUpgradeService().EnsureReadyAsync(Path.GetFullPath(options.DatabasePath));
    var result = await new MetadataWriteBackService(new XmpSidecarMetadataWriter())
        .WriteAsync(metadataDbContext, onlyCorrected: !options.WriteAllMetadata);

    Console.WriteLine($"Database:  {Path.GetFullPath(options.DatabasePath)}");
    Console.WriteLine("Mode:      metadata write-back");
    Console.WriteLine("Target:    XMP sidecars");
    Console.WriteLine($"Attempted: {result.Attempted}");
    Console.WriteLine($"Written:   {result.Written}");
    Console.WriteLine($"Skipped:   {result.Skipped}");
    Console.WriteLine($"Failed:    {result.Failed}");
    return result.Failed == 0 ? 0 : 4;
}

var settings = new PreprocessingSettings(
    InputRoot: Path.GetFullPath(options.InputRoot),
    OutputRoot: Path.GetFullPath(options.OutputRoot),
    Execute: options.Execute,
    AllowOutputInsideInput: options.AllowOutputInsideInput);
ApplicationStoragePaths.RequireOutsideInstallation(settings.OutputRoot);
if (!string.IsNullOrWhiteSpace(options.DatabasePath))
{
    ApplicationStoragePaths.RequireOutsideInstallation(options.DatabasePath);
    if (File.Exists(options.DatabasePath)) await new DatabaseUpgradeService().EnsureReadyAsync(options.DatabasePath);
}

if (!Directory.Exists(settings.InputRoot))
{
    Console.Error.WriteLine($"Input folder does not exist: {settings.InputRoot}");
    return 1;
}

var runStartedAtUtc = DateTimeOffset.UtcNow;
var scanner = new FileSystemScanner();
var classifier = new SimpleFileClassifier();
var hashService = new FileSystemHashService();
var metadataReader = new ExifToolMetadataReader(new FileSystemMetadataReader());
var dateInference = new DateInferenceService();
var planner = new OutputPlanner();
var validator = new OutputPlanValidator();
var manifestWriter = new PreprocessingManifestWriter();
var operationLogWriter = new OperationLogWriter();
var executor = new ArchiveExecutor(hashService);

Console.WriteLine($"Input:  {settings.InputRoot}");
Console.WriteLine($"Output: {settings.OutputRoot}");
Console.WriteLine(settings.Execute ? "Mode:   execute" : "Mode:   dry-run");

var analyzedFiles = new List<AnalyzedFile>();
var allFiles = Directory.EnumerateFiles(settings.InputRoot, "*", SearchOption.AllDirectories)
    .Select(path => new
    {
        Path = path,
        FileName = Path.GetFileName(path),
        Extension = Path.GetExtension(path)
    })
    .ToList();
var totalFiles = allFiles.Count(file => !PreprocessingFileFilter.ShouldSkip(file.FileName, file.Extension));
var skippedFiles = allFiles.Count - totalFiles;
ReportProgress("Scanning", allFiles.Count, allFiles.Count, $"Found {totalFiles} processable file(s). Skipped {skippedFiles}.");
await foreach (var scannedFile in scanner.ScanAsync(settings.InputRoot))
{
    if (PreprocessingFileFilter.ShouldSkip(scannedFile))
    {
        continue;
    }

    var classification = await classifier.ClassifyAsync(scannedFile);
    var hash = await hashService.ComputeSha256Async(scannedFile.FullPath);
    var dateEvidence = await metadataReader.ReadDateEvidenceAsync(scannedFile);
    var inferredDate = dateInference.Infer(dateEvidence);

    analyzedFiles.Add(new AnalyzedFile(
        ScannedFile: scannedFile,
        MediaKind: classification.MediaKind,
        Sha256Hash: hash,
        DateEvidence: dateEvidence,
        DateInference: inferredDate));
    ReportProgress("Analyzing", analyzedFiles.Count, totalFiles, $"Analyzed {analyzedFiles.Count} of {totalFiles}: {scannedFile.OriginalFileName}");
}

ReportProgress("Planning", 0, 1, "Building deterministic output plan...");
var run = new PreprocessingRun(settings, runStartedAtUtc, analyzedFiles);
var plan = planner.CreatePlan(run);
if (options.ApprovedPlanPath is not null)
{
    try
    {
        await PreprocessingPlanApproval.ValidateAsync(options.ApprovedPlanPath, plan);
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
    {
        Console.Error.WriteLine(exception.Message);
        return 2;
    }
}

var validationErrors = validator.Validate(plan, options.PreviewReplacingOutput);
if (validationErrors.Count > 0)
{
    Console.Error.WriteLine("Plan validation failed:");
    foreach (var error in validationErrors)
    {
        Console.Error.WriteLine($"- {error}");
    }

    return 2;
}
ReportProgress("Planning", 1, 1, "Output plan validated.");

ReportProgress("Writing manifest", 0, 1, "Writing pre-copy manifest and operation log...");
if (options.ManifestPath is not null && File.Exists(options.ManifestPath))
{
    Console.Error.WriteLine($"Manifest already exists: {options.ManifestPath}");
    return 2;
}

var manifestPath = await manifestWriter.WriteAsync(plan, manifestPath: options.ManifestPath);
var operationLogPath = await operationLogWriter.WriteAsync(plan);
ReportProgress("Writing manifest", 1, 1, "Pre-copy manifest and operation log written.");

if (settings.Execute)
{
    ReportProgress("Copying", 0, plan.Operations.Count, "Copying and verifying files...");
    var executedOperations = await executor.ExecuteAsync(
        plan,
        operationProgress => ReportProgress(
            "Copying",
            operationProgress.CompletedOperations,
            operationProgress.TotalOperations,
                $"Copied and verified {operationProgress.CompletedOperations} of {operationProgress.TotalOperations} file(s)."));
    plan = plan with { Operations = executedOperations, ExecutionCompleted = true };
    manifestPath = await manifestWriter.WriteAsync(plan, manifestPath: manifestPath);
    operationLogPath = await operationLogWriter.WriteAsync(plan);
}

var failedOperations = plan.Operations.Where(operation => operation.ExecutionResult == "Failed").ToList();
if (failedOperations.Count > 0)
{
    PrintRunSummary();
    Console.Error.WriteLine($"Completed with {failedOperations.Count} failed operation(s). See operation log.");
    foreach (var failedOperation in failedOperations.Take(10))
    {
        Console.Error.WriteLine($"- {failedOperation.SourcePath} -> {failedOperation.DestinationPath}: {failedOperation.ErrorMessage ?? "failed"}");
    }

    return 3;
}

if (!string.IsNullOrWhiteSpace(options.DatabasePath))
{
    await using var dbContext = PhotoArchiveDbContextFactory.Create(Path.GetFullPath(options.DatabasePath));
    await new DatabaseUpgradeService().EnsureReadyAsync(Path.GetFullPath(options.DatabasePath));
    ReportProgress("Importing", 0, 1, "Importing preprocessing results into database...");
    var importResult = await new PreprocessingPlanImporter().ImportAsync(dbContext, plan);
    ReportProgress("Importing", 1, 1, "Preprocessing results imported into database.");
    Console.WriteLine($"Database:      {Path.GetFullPath(options.DatabasePath)}");
    Console.WriteLine($"DB files:      {importResult.ArchiveFiles}");
    Console.WriteLine($"DB metadata:   {importResult.MetadataRows}");
    Console.WriteLine($"DB duplicates: {importResult.DuplicateGroups}");
    Console.WriteLine($"DB operations: {importResult.OperationLogs}");

    if (settings.Execute)
    {
        await new PreprocessingThumbnailService().GenerateAsync(
            dbContext,
            settings.OutputRoot,
            thumbnailProgress => ReportProgress(
                "Thumbnails",
                thumbnailProgress.CompletedFiles,
                thumbnailProgress.TotalFiles,
                thumbnailProgress.CurrentFileName is null
                    ? $"Processed thumbnail generation for {thumbnailProgress.TotalFiles} supported media file(s)."
                    : $"Generated {thumbnailProgress.CompletedFiles} of {thumbnailProgress.TotalFiles} thumbnail(s): {thumbnailProgress.CurrentFileName}"));

        ReportProgress("Writing final manifest", 0, 1, "Writing post-thumbnail manifest and operation log...");
        manifestPath = await manifestWriter.WriteAsync(plan, dbContext, manifestPath: manifestPath);
        ReportProgress("Writing final manifest", 1, 1, "Post-thumbnail manifest and operation log written.");
    }
}
else if (settings.Execute)
{
    ReportProgress("Writing final manifest", 1, 1, "Post-copy manifest and operation log written.");
}

PrintRunSummary();
return 0;

void PrintRunSummary()
{
    Console.WriteLine($"Files scanned: {analyzedFiles.Count}");
    Console.WriteLine($"Files skipped: {skippedFiles}");
    Console.WriteLine($"Manifest:      {manifestPath}");
    Console.WriteLine($"Operation log: {operationLogPath}");
}

static void ReportProgress(string phase, int processed, int total, string message)
{
    Console.WriteLine($"PROGRESS|{EscapeProgressField(phase)}|{processed}|{total}|{EscapeProgressField(message)}");
    Console.Out.Flush();
}

static string EscapeProgressField(string value)
{
    return value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("|", "\\|", StringComparison.Ordinal)
        .Replace("\r", "\\r", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal);
}
