using System.Diagnostics;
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


// Preserve automation and metadata commands while routing all external preprocessing to Rust.
ApplicationStoragePaths.RequireOutsideInstallation(options.OutputRoot);
if (options.DatabasePath is { } database)
{
    ApplicationStoragePaths.RequireOutsideInstallation(database);
    if (File.Exists(database)) await new DatabaseUpgradeService().EnsureReadyAsync(database);
}
var executableName = OperatingSystem.IsWindows() ? "Rust-preprocessor.exe" : "Rust-preprocessor";
var executable = Path.Combine(AppContext.BaseDirectory, executableName);
if (!File.Exists(executable))
{
    for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
    {
        if (!File.Exists(Path.Combine(directory.FullName, "PhotoArchive.slnx"))) continue;
        var target = Path.Combine(directory.FullName, "src", "PhotoArchive.Preprocessor", "target");
        executable = Path.Combine(target, "x86_64-pc-windows-msvc", "release", executableName);
        if (!File.Exists(executable)) executable = Path.Combine(target, "release", executableName);
        break;
    }
}
if (!File.Exists(executable))
{
    Console.Error.WriteLine("Build or install Rust-preprocessor before starting preprocessing.");
    return 2;
}
var manifest = options.ManifestPath ?? Path.Combine(options.OutputRoot, "Manifests", $"preprocessing-{Guid.NewGuid():N}.json");
var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
foreach (var value in new[] { "--input", options.InputRoot, "--output", options.OutputRoot, "--manifest", manifest })
    start.ArgumentList.Add(value);
if (options.Execute) start.ArgumentList.Add("--execute");
if (options.AllowOutputInsideInput) start.ArgumentList.Add("--allow-output-inside-input");
if (options.PreviewReplacingOutput) start.ArgumentList.Add("--preview-replacing-output");
if (options.ApprovedPlanPath is { } approved)
{
    start.ArgumentList.Add("--approved-plan");
    start.ArgumentList.Add(approved);
}
using var rust = Process.Start(start) ?? throw new IOException("Unable to start Rust-preprocessor.");
await Task.WhenAll(ForwardAsync(rust.StandardOutput, Console.Out), ForwardAsync(rust.StandardError, Console.Error),
    rust.WaitForExitAsync());
if (rust.ExitCode == 0 && options.DatabasePath is { } databasePath)
    await new PreprocessingManifestImporter().ImportAsync(manifest, options.InputRoot, options.OutputRoot, databasePath);
return rust.ExitCode;

static async Task ForwardAsync(StreamReader source, TextWriter destination)
{
    while (await source.ReadLineAsync() is { } line)
        await destination.WriteLineAsync(line);
}
