namespace PhotoArchive.Core.Preprocessing;

public sealed record DateInferenceEvidence(
    string OriginalFileName,
    DateTimeOffset? ExifDateTimeOriginal = null,
    DateTimeOffset? ExifCreateDate = null,
    DateTimeOffset? XmpDateCreated = null,
    DateTimeOffset? FileCreatedDate = null,
    DateTimeOffset? FileModifiedDate = null,
    string? CameraMake = null,
    string? CameraModel = null,
    int? Width = null,
    int? Height = null);
