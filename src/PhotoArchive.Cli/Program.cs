using PhotoArchive.App.Review;
using PhotoArchive.App.Diagnostics;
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


if (Path.GetRelativePath(options.InputRoot, options.OutputRoot) == ".")
{
    Console.Error.WriteLine("Input and output must use different directories.");
    return 2;
}
var scratch = options.DatabasePath is null ? Directory.CreateTempSubdirectory("photoarchive-cli-") : null;
try
{
    var request = new PreprocessorRunRequest(options.InputRoot, options.OutputRoot,
        options.DatabasePath ?? Path.Combine(scratch!.FullName, "review.db"), new ConsoleProgress(),
        DateTimeOffset.UtcNow, CancellationToken.None)
    {
        Execute = options.Execute,
        PreviewReplacingOutput = options.PreviewReplacingOutput,
        AllowOutputInsideInput = options.AllowOutputInsideInput,
        ApprovedManifestPath = options.ApprovedPlanPath
    };
    if (options.ManifestPath is { } path) request = request with { ManifestPath = path };
    if (File.Exists(request.ManifestPath)) throw new IOException("Manifest already exists.");
    await new CSharpInProcessPreprocessorRunner(AppLog.Current, new PlaceholderVideoThumbnailService()).RunAsync(request);
    Console.WriteLine($"Manifest: {request.ManifestPath}");
    return 0;
}
catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(error.Message);
    return error.Message.StartsWith("Completed with ", StringComparison.Ordinal) ? 3 : 2;
}
finally
{
    if (scratch is not null)
    {
        var builder = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = Path.Combine(scratch.FullName, "review.db"), Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWriteCreate, Pooling = true };
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(builder.ConnectionString);
        Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
        scratch.Delete(recursive: true);
    }
}

sealed class ConsoleProgress : IProgress<DirectorySetupProgress>
{
    public void Report(DirectorySetupProgress progress) =>
        Console.WriteLine($"PROGRESS|{progress.Phase}|{progress.FilesProcessed}|{progress.TotalFiles}|{progress.Message}");
}
