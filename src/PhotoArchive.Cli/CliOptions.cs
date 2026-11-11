using System.Diagnostics.CodeAnalysis;
using PhotoArchive.Infrastructure.Manifest;

internal sealed record CliOptions(
    string InputRoot,
    string OutputRoot,
    bool Execute,
    bool AllowOutputInsideInput,
    string? DatabasePath,
    string? ManifestPath,
    string? ApprovedPlanPath,
    bool PreviewReplacingOutput,
    bool WriteMetadata,
    bool WriteAllMetadata)
{
    private static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--input", "--output", "--db", "--manifest", "--approved-plan"
    };

    private static readonly HashSet<string> Switches = new(StringComparer.OrdinalIgnoreCase)
    {
        "--execute", "--allow-output-inside-input", "--write-metadata", "--write-all-metadata", "--preview-replacing-output"
    };

    public static bool TryParse(string[] args, [NotNullWhen(true)] out CliOptions? options, out string? error)
    {
        options = null;
        error = null;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var switches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var positionalPaths = new List<string>();

        for (var index = 0; index < args.Length; index++)
        {
            var token = args[index];
            if (!token.StartsWith('-'))
            {
                positionalPaths.Add(token);
                continue;
            }

            var parts = token.Split('=', 2);
            var name = parts[0];
            if (Switches.Contains(name))
            {
                if (parts.Length > 1 || !switches.Add(name))
                {
                    error = $"Flag '{name}' can appear once and takes no value.";
                    return false;
                }
            }
            else if (ValueOptions.Contains(name))
            {
                var value = parts.Length == 2 ? parts[1] : ReadNextValue(args, ref index);
                if (string.IsNullOrWhiteSpace(value))
                {
                    error = $"Option '{name}' requires a value.";
                    return false;
                }

                if (!values.TryAdd(name, value))
                {
                    error = $"Option '{name}' can appear only once.";
                    return false;
                }
            }
            else
            {
                error = $"Unknown option '{name}'.";
                return false;
            }
        }

        var writeMetadata = switches.Contains("--write-metadata");
        var writeAll = switches.Contains("--write-all-metadata");
        var execute = switches.Contains("--execute");
        var allowNestedOutput = switches.Contains("--allow-output-inside-input");
        var input = values.GetValueOrDefault("--input");
        var output = values.GetValueOrDefault("--output");
        var database = values.GetValueOrDefault("--db");
        var manifest = values.GetValueOrDefault("--manifest");
        var approvedPlan = values.GetValueOrDefault("--approved-plan");
        var previewReplacingOutput = switches.Contains("--preview-replacing-output");
        if (writeMetadata)
        {
            if (database is null || execute || allowNestedOutput || input is not null || output is not null
                || manifest is not null || approvedPlan is not null || previewReplacingOutput || positionalPaths.Count > 0)
            {
                error = "--write-metadata requires --db and accepts only --write-all-metadata alongside it.";
                return false;
            }
        }

        else if (writeAll || (database is not null && !execute))
        {
            error = writeAll
                ? "--write-all-metadata requires --write-metadata."
                : "--db requires --execute or --write-metadata.";
            return false;
        }

        if ((approvedPlan is not null && !execute) || (previewReplacingOutput && execute))
        {
            error = approvedPlan is not null && !execute
                ? "--approved-plan requires --execute."
                : "--preview-replacing-output is only available for a dry run.";
            return false;
        }

        var remainingPaths = new Queue<string>(positionalPaths);
        if (input is null && remainingPaths.TryDequeue(out var positionalInput))
        {
            input = positionalInput;
        }

        if (output is null && remainingPaths.TryDequeue(out var positionalOutput))
        {
            output = positionalOutput;
        }

        if (remainingPaths.Count > 0 || (!writeMetadata && string.IsNullOrWhiteSpace(input)))
        {
            error = "Supply an input folder and at most one output folder. Use named options to resolve ambiguous paths.";
            return false;
        }

        try
        {
            input = Path.GetFullPath(input ?? ".");
            output = Path.GetFullPath(output ?? CreateDefaultOutputRoot(input));
            database = database is null ? null : Path.GetFullPath(database);
            manifest = manifest is null ? null : PreprocessingManifestWriter.GetManifestPath(output, manifest);
            approvedPlan = approvedPlan is null ? null : Path.GetFullPath(approvedPlan);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"Invalid path: {exception.Message}";
            return false;
        }

        options = new CliOptions(input, output, execute, allowNestedOutput, database, manifest, approvedPlan, previewReplacingOutput, writeMetadata, writeAll);
        return true;
    }

    public static void PrintUsage()
    {
        Console.WriteLine("Usage:");
        Console.WriteLine("  PhotoArchive.Cli --input <folder> [--output <folder>] [--execute [--db <sqlite-file>]]");
        Console.WriteLine("  PhotoArchive.Cli <input-folder> [<output-folder>] [--execute]");
        Console.WriteLine("  PhotoArchive.Cli --write-metadata --db <sqlite-file> [--write-all-metadata]");
        Console.WriteLine();
        Console.WriteLine("Without --execute, the command writes a dry-run manifest and operation log only.");
        Console.WriteLine("--manifest selects a preprocessing-*.json file in the output Manifests folder.");
        Console.WriteLine("--approved-plan verifies that an execute run matches a previously saved dry run.");
        Console.WriteLine("Metadata write-back writes XMP sidecars and defaults to manually corrected photos only.");
    }

    private static string? ReadNextValue(string[] args, ref int index)
    {
        return index + 1 < args.Length && !args[index + 1].StartsWith('-') ? args[++index] : null;
    }

    private static string CreateDefaultOutputRoot(string input)
    {
        var parent = Directory.GetParent(input)?.FullName ?? input;
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(input));
        return Path.Combine(parent, $"{name}_archive");
    }
}
