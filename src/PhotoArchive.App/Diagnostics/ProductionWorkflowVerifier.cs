using System.Security.Cryptography;
using System.Text.Json;
using ImageMagick;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.App.Review;
using PhotoArchive.Core;
using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Metadata;
using PhotoArchive.Infrastructure.Persistence;
using SkiaSharp;

namespace PhotoArchive.App.Diagnostics;

/// <summary>Package smoke checks using generated media in a new, explicitly supplied scratch directory.</summary>
internal static class ProductionWorkflowVerifier
{
    public static async Task<int> RunAsync(string directory)
    {
        try
        {
            using var installedOperation = PhotoArchive.Infrastructure.InstalledOperationGate.Current.AcquireWork();
            var root = Path.GetFullPath(directory);
            if (Path.Exists(root)) throw new IOException("Workflow verification requires a new scratch directory.");
            var input = Path.Combine(root, "original 日本語");
            Directory.CreateDirectory(input);
            var original = Path.Combine(input, "20070414-fixture.jpg");
            using (var image = new MagickImage(MagickColors.CadetBlue, 32, 24)) image.Write(original);
            var originalBytes = await File.ReadAllBytesAsync(original);
            var hash = Convert.ToHexString(SHA256.HashData(originalBytes));
            var output = Path.Combine(root, "managed");
            var database = Path.Combine(root, "review.db");
            var runner = new CSharpInProcessPreprocessorRunner(new FileApplicationLogger(Path.Combine(root, "logs")), new PlaceholderVideoThumbnailService());
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var request = new PreprocessorRunRequest(input, output, database, null, DateTimeOffset.UtcNow, timeout.Token) { Execute = false };
            await runner.RunAsync(request);
            if (Directory.Exists(Path.Combine(output, "Photos"))) throw new IOException("Preview copied files.");
            await runner.RunAsync(request with { Execute = true, ApprovedManifestPath = request.ManifestPath, ManifestPath = Path.Combine(output, "Manifests", "preprocessing-executed.json") });
            await using var context = PhotoArchiveDbContextFactory.Create(database);
            var file = await context.ArchiveFiles.SingleAsync(timeout.Token);
            if (file.Status != ArchiveFileStatus.Processed || file.ThumbnailStatus != ThumbnailStatus.Generated || !File.Exists(file.ThumbnailPath))
                throw new IOException("In-process import or thumbnail generation failed.");
            var managedBytes = await File.ReadAllBytesAsync(file.CurrentPath!, timeout.Token);
            if (!originalBytes.SequenceEqual(managedBytes)) throw new IOException("Preprocessing changed file bytes.");
            var metadata = await context.PhotoMetadata.SingleAsync(timeout.Token);
            metadata.Title = "Årets bild 日本語";
            await context.SaveChangesAsync(timeout.Token);
            var service = new ManagedMetadataWriteService(database);
            await service.WriteAsync(file.Id, MetadataWriteMode.XmpSidecar, cancellationToken: timeout.Token);
            if (!(await File.ReadAllTextAsync(XmpSidecarMetadataWriter.GetSidecarPath(file.CurrentPath!), timeout.Token)).Contains(metadata.Title, StringComparison.Ordinal))
                throw new IOException("Sidecar export failed.");
            await service.WriteAsync(file.Id, MetadataWriteMode.EmbeddedJpeg, confirmed: true, cancellationToken: timeout.Token);
            var log = await context.OperationLogs.SingleAsync(row => row.OperationType == "EmbeddedMetadataWrite" && row.Result == "Written", timeout.Token);
            var audit = JsonSerializer.Deserialize<MetadataWriteAudit>(log.ErrorMessage!)!;
            if (Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(audit.Backup, timeout.Token))) != hash)
                throw new IOException("Embedded export backup differs from the original.");
            if (!await context.ManualCorrections.AnyAsync(row => row.FieldName == "EmbeddedDateTimeOriginal", timeout.Token))
                throw new IOException("Date export audit is missing.");
            using var before = SKBitmap.Decode(originalBytes);
            using var after = SKBitmap.Decode(file.CurrentPath);
            if (before is null || after is null || !before.Pixels.SequenceEqual(after.Pixels)) throw new IOException("Metadata export changed image pixels.");
            var finalOriginal = await File.ReadAllBytesAsync(original, timeout.Token);
            if (!originalBytes.SequenceEqual(finalOriginal)) throw new IOException("Original changed.");
            Console.WriteLine(JsonSerializer.Serialize(new { Success = true, Version = ApplicationVersion.Current,
                InProcessPreviewAndExecution = true, ThumbnailGenerated = true, SidecarExport = true,
                EmbeddedExport = true, BackupVerified = true, AuditsVerified = true, OriginalPreserved = true }));
            return 0;
        }
        catch (Exception error)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { Success = false, Error = error.Message }));
            return 1;
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); }
    }
}
