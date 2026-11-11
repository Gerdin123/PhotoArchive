using PhotoArchive.Core.Preprocessing;

namespace PhotoArchive.Infrastructure.Manifest;

public static class PreprocessingPlanApproval
{
    public static async Task ValidateAsync(
        string approvedManifestPath, OutputPlan current, CancellationToken cancellationToken = default)
    {
        var approved = await new PreprocessingManifestReader().ReadAsync(approvedManifestPath, cancellationToken);
        if (approved.SchemaVersion != PreprocessingManifest.CurrentSchemaVersion
            || approved.Settings.Execute || approved.ExecutionCompleted
            || approved.Settings.AllowOutputInsideInput != current.Settings.AllowOutputInsideInput
            || !string.Equals(approved.InputRoot, current.Settings.InputRoot, StringComparison.Ordinal)
            || !string.Equals(approved.OutputRoot, current.Settings.OutputRoot, StringComparison.Ordinal)
            || approved.Files.Count != current.Operations.Count
            || !approved.Files.Zip(current.Operations).All(pair => Matches(pair.First, pair.Second)))
        {
            throw new InvalidOperationException("The approved plan no longer matches the current files and destinations. Run another dry run.");
        }
    }

    private static bool Matches(ManifestFileRecord preview, PlannedFileOperation current)
    {
        return preview is not null
            && preview.ExecutionResult == "Planned"
            && preview.SourcePath == current.SourcePath
            && preview.PlannedDestination == current.DestinationPath
            && preview.Sha256Hash == current.Sha256Hash
            && preview.MediaKind == current.MediaKind
            && preview.InferredDate == current.InferredTakenDate
            && preview.DateConfidence == current.DateConfidence
            && preview.DateSource == current.DateSource
            && preview.IsDuplicate == current.IsDuplicate
            && preview.CanonicalSourcePath == current.CanonicalSourcePath
            && preview.DuplicateGroupId == current.DuplicateGroupId
            && preview.FileSizeBytes == current.FileSizeBytes;
    }
}
