using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;
using System.Text.Json.Serialization;

namespace PhotoArchive.Infrastructure.Manifest;

public sealed record ManifestFileRecord(
    string SourcePath,
    string PlannedDestination,
    string Sha256Hash,
    MediaKind MediaKind,
    DateTimeOffset? InferredDate,
    DateConfidence DateConfidence,
    string DateSource,
    bool IsDuplicate,
    string? DuplicateGroupId,
    string? CanonicalSourcePath,
    string ExecutionResult,
    string? Error,
    string? ThumbnailPath = null,
    ThumbnailStatus? ThumbnailStatus = null,
    long? FileSizeBytes = null,
    DateInferenceEvidence? DateEvidence = null,
    string? AverageColorHex = null,
    string? PerceptualHash = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ThumbnailError = null);
