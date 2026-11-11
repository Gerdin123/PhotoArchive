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

var options = CliOptions.Parse(args);
if (options is null)
{
    CliOptions.PrintUsage();
    return 1;
}

if (options.WriteMetadata)
{
    if (string.IsNullOrWhiteSpace(options.DatabasePath))
    {
        Console.Error.WriteLine("--db is required with --write-metadata.");
        return 1;
    }

    await using var metadataDbContext = PhotoArchiveDbContextFactory.Create(Path.GetFullPath(options.DatabasePath));
    await metadataDbContext.Database.MigrateAsync();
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
var validationErrors = validator.Validate(plan);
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
var manifestPath = await manifestWriter.WriteAsync(plan);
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
    plan = plan with { Operations = executedOperations };
}

if (!string.IsNullOrWhiteSpace(options.DatabasePath))
{
    await using var dbContext = PhotoArchiveDbContextFactory.Create(Path.GetFullPath(options.DatabasePath));
    await dbContext.Database.MigrateAsync();
    ReportProgress("Importing", 0, 1, "Importing preprocessing results into database...");
    var importResult = await new PreprocessingPlanImporter().ImportAsync(dbContext, plan);
    ReportProgress("Importing", 1, 1, "Preprocessing results imported into database.");
    Console.WriteLine($"Database:      {Path.GetFullPath(options.DatabasePath)}");
    Console.WriteLine($"DB files:      {importResult.ArchiveFiles}");
    Console.WriteLine($"DB metadata:   {importResult.MetadataRows}");
    Console.WriteLine($"DB duplicates: {importResult.DuplicateGroups}");
    Console.WriteLine($"DB operations: {importResult.OperationLogs}");

    var failedOperations = plan.Operations
        .Where(operation => operation.ExecutionResult == "Failed")
        .ToList();
    if (failedOperations.Count > 0)
    {
        if (settings.Execute)
        {
            ReportProgress("Writing final manifest", 0, 1, "Writing post-copy manifest and operation log...");
            manifestPath = await manifestWriter.WriteAsync(plan, dbContext);
            operationLogPath = await operationLogWriter.WriteAsync(plan);
            ReportProgress("Writing final manifest", 1, 1, "Post-copy manifest and operation log written.");
        }

        PrintRunSummary();
        Console.Error.WriteLine($"Completed with {failedOperations.Count} failed operation(s). Skipping thumbnail generation. See operation log.");
        foreach (var failedOperation in failedOperations.Take(10))
        {
            Console.Error.WriteLine($"- {failedOperation.SourcePath} -> {failedOperation.DestinationPath}: {failedOperation.ErrorMessage ?? "failed"}");
        }

        return 3;
    }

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
        manifestPath = await manifestWriter.WriteAsync(plan, dbContext);
        operationLogPath = await operationLogWriter.WriteAsync(plan);
        ReportProgress("Writing final manifest", 1, 1, "Post-thumbnail manifest and operation log written.");
    }
}
else if (settings.Execute)
{
    ReportProgress("Writing final manifest", 0, 1, "Writing post-copy manifest and operation log...");
    manifestPath = await manifestWriter.WriteAsync(plan);
    operationLogPath = await operationLogWriter.WriteAsync(plan);
    ReportProgress("Writing final manifest", 1, 1, "Post-copy manifest and operation log written.");
}

var remainingFailedOperations = plan.Operations
    .Where(operation => operation.ExecutionResult == "Failed")
    .ToList();
if (remainingFailedOperations.Count > 0)
{
    PrintRunSummary();
    Console.Error.WriteLine($"Completed with {remainingFailedOperations.Count} failed operation(s). See operation log.");
    foreach (var failedOperation in remainingFailedOperations.Take(10))
    {
        Console.Error.WriteLine($"- {failedOperation.SourcePath} -> {failedOperation.DestinationPath}: {failedOperation.ErrorMessage ?? "failed"}");
    }

    return 3;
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

internal sealed record CliOptions(
    string InputRoot,
    string OutputRoot,
    bool Execute,
    bool AllowOutputInsideInput,
    string? DatabasePath,
    bool WriteMetadata,
    bool WriteAllMetadata)
{
    public static CliOptions? Parse(string[] args)
    {
        var input = GetOption(args, "--input");
        var output = GetOption(args, "--output");
        var databasePath = GetOption(args, "--db");
        var positional = args.Where(arg => !arg.StartsWith("--", StringComparison.Ordinal)).ToList();
        var writeMetadata = HasFlag(args, "--write-metadata");

        input ??= positional.Count > 0 ? positional[0] : null;
        if (string.IsNullOrWhiteSpace(input) && !writeMetadata)
        {
            return null;
        }

        output ??= positional.Count > 1 ? positional[1] : CreateDefaultOutputRoot(input ?? ".");

        return new CliOptions(
            InputRoot: input ?? ".",
            OutputRoot: output,
            Execute: HasFlag(args, "--execute"),
            AllowOutputInsideInput: HasFlag(args, "--allow-output-inside-input"),
            DatabasePath: databasePath,
            WriteMetadata: writeMetadata,
            WriteAllMetadata: HasFlag(args, "--write-all-metadata"));
    }

    public static void PrintUsage()
    {
        Console.WriteLine("Usage:");
        Console.WriteLine("  PhotoArchive.Cli --input <folder> [--output <folder>] [--db <sqlite-file>] [--execute]");
        Console.WriteLine("  PhotoArchive.Cli --write-metadata --db <sqlite-file> [--write-all-metadata]");
        Console.WriteLine();
        Console.WriteLine("Without --execute, the command writes a dry-run manifest and operation log only.");
        Console.WriteLine("Metadata write-back writes XMP sidecars and defaults to manually corrected photos only.");
    }

    private static string CreateDefaultOutputRoot(string input)
    {
        var fullInput = Path.GetFullPath(input);
        var parent = Directory.GetParent(fullInput)?.FullName ?? fullInput;
        var name = Path.GetFileName(fullInput.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return Path.Combine(parent, $"{name}_archive");
    }

    private static bool HasFlag(string[] args, string flag)
    {
        return args.Any(arg => arg.Equals(flag, StringComparison.OrdinalIgnoreCase));
    }

    private static string? GetOption(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.Equals(name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                return args[i + 1];
            }

            if (arg.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
            {
                return arg[(name.Length + 1)..];
            }
        }

        return null;
    }
}
