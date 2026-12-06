namespace PhotoArchive.Core.Domain;

public static class TagRules
{
    public static string NormalizeName(string? name, TagType type)
    {
        if (string.IsNullOrWhiteSpace(name) || !Enum.IsDefined(type))
            throw new ArgumentException("Enter a tag name and select a valid tag type.");
        return name.Trim();
    }
}

public sealed class TagCollisionException() : InvalidOperationException("A tag with this name and type already exists. Choose another name or merge the tags.");
