using PhotoArchive.Core.Domain;

namespace PhotoArchive.Core.Tests;

public sealed class ArchiveRestoreNamingTests
{
    [Theory]
    [InlineData("20200102 - 1.jpg", MediaKind.SupportedImage, ArchiveFileStatus.Processed, 2, "20200102 - 2.jpg")]
    [InlineData("20200102 - 4.JPG", MediaKind.SupportedImage, ArchiveFileStatus.NeedsReview, 3, "20200102 - 6.JPG")]
    [InlineData("clip.mp4", MediaKind.SupportedVideo, ArchiveFileStatus.Processed, 2, "clip (2).mp4")]
    [InlineData("document.txt", MediaKind.Unsupported, ArchiveFileStatus.Processed, 3, "document (3).txt")]
    [InlineData("20200102 - 1.jpg", MediaKind.SupportedImage, ArchiveFileStatus.Duplicate, 2, "20200102 - 1 (2).jpg")]
    [InlineData("UnknownDate - 12.jpg", MediaKind.SupportedImage, ArchiveFileStatus.Processed, 2, "UnknownDate - 12 (2).jpg")]
    [InlineData("20200102 - 1.jpg", MediaKind.SupportedImage, ArchiveFileStatus.Processed, 1, "20200102 - 1.jpg")]
    public void Restore_collision_names_follow_archive_rules(string previous, MediaKind kind, ArchiveFileStatus status, int ordinal, string expected) =>
        Assert.Equal(expected, Path.GetFileName(ArchiveRestoreNaming.Candidate(Path.Combine("archive", previous), kind, status, ordinal)));
}
