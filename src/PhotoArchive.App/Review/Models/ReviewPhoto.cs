using PhotoArchive.Core.Domain;

namespace PhotoArchive.App.Review;

public sealed record ReviewPhoto(
    Guid Id,
    string OriginalPath,
    string? CurrentPath,
    string OriginalFileName,
    MediaKind MediaKind,
    ArchiveFileStatus Status,
    string? Sha256Hash,
    string? ThumbnailPath,
    DateTimeOffset? InferredTakenDate,
    DateConfidence DateConfidence,
    string? Title,
    string Tags,
    int? Width = null,
    int? Height = null)
{
    public string Resolution => Width is > 0 && Height is > 0 ? $"{Width} × {Height} px" : string.Empty;
    public string DisplayDate => InferredTakenDate?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "Unknown";
    public string DisplayName => string.IsNullOrWhiteSpace(Title) ? OriginalFileName : Title.Trim();
    public string DisplayTitle => $"{DisplayDate}  {DisplayName}";
}
