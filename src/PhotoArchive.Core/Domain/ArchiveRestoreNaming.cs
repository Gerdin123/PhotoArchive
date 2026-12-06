using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoArchive.Core.Domain;

public static partial class ArchiveRestoreNaming
{
    public static string Candidate(string previousPath, MediaKind kind, ArchiveFileStatus previousStatus, int ordinal)
    {
        if (ordinal < 1) throw new ArgumentOutOfRangeException(nameof(ordinal));
        if (ordinal == 1) return previousPath;
        var directory = Path.GetDirectoryName(previousPath)!;
        var name = Path.GetFileNameWithoutExtension(previousPath);
        var extension = Path.GetExtension(previousPath);
        var match = SequenceName().Match(name);
        if (kind == MediaKind.SupportedImage && previousStatus != ArchiveFileStatus.Duplicate && match.Success
            && DateOnly.TryParseExact(match.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            && int.TryParse(match.Groups[2].Value, CultureInfo.InvariantCulture, out var sequence) && sequence >= 1)
            return Path.Combine(directory, $"{match.Groups[1].Value} - {checked(sequence + ordinal - 1)}{extension}");
        return Path.Combine(directory, $"{name} ({ordinal}){extension}");
    }

    [GeneratedRegex(@"^(\d{8}) - (\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex SequenceName();
}
