using PhotoArchive.Core.Domain;

namespace PhotoArchive.Core.Preprocessing;

public sealed record PlannedFileOperation(
    string SourcePath,
    string DestinationPath,
    MediaKind MediaKind,
    string Sha256Hash,
    DateTimeOffset? InferredTakenDate,
    DateConfidence DateConfidence,
    string DateSource,
    bool IsDuplicate,
    string? CanonicalSourcePath,
    string? DuplicateGroupId,
    string ExecutionResult = "Planned",
    string? ErrorMessage = null,
    string? CameraMake = null,
    string? CameraModel = null,
    int? Width = null,
    int? Height = null,
    long? FileSizeBytes = null,
    DateInferenceEvidence? DateEvidence = null,
    string? ThumbnailPath = null,
    ThumbnailStatus? ThumbnailStatus = null,
    string? AverageColorHex = null,
    string? PerceptualHash = null,
    string? ThumbnailError = null);
