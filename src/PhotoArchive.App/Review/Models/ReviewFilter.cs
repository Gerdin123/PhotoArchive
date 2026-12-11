using PhotoArchive.Core.Domain;

namespace PhotoArchive.App.Review;

public sealed record ReviewFilter(
    string? SearchText = null,
    ArchiveFileStatus? Status = null,
    Guid? TagId = null,
    IReadOnlyList<Guid>? TagIds = null,
    bool NoTagsOnly = false,
    bool DuplicatesOnly = false,
    bool IncludeDuplicates = false,
    bool IncludeUnsupported = false,
    bool IncludeDeleted = false,
    bool UncertainOrUnprocessedOnly = false,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    ReviewMediaTypeFilter MediaType = ReviewMediaTypeFilter.All,
    ReviewSortMode SortMode = ReviewSortMode.DateAscending,
    DateOnly? CalendarFrom = null,
    DateOnly? CalendarThrough = null,
    bool NeedsReviewOnly = false,
    bool UncertainDateOnly = false,
    bool MissingMetadataOnly = false,
    bool UnfinishedOnly = false,
    bool ThumbnailJpegsOnly = false);
