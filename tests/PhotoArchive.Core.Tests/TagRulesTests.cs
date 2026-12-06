using PhotoArchive.Core.Domain;

namespace PhotoArchive.Core.Tests;

public sealed class TagRulesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    public void Empty_names_are_rejected(string? name) => Assert.Throws<ArgumentException>(() => TagRules.NormalizeName(name, TagType.Custom));

    [Fact]
    public void Unsupported_tag_types_are_rejected() => Assert.Throws<ArgumentException>(() => TagRules.NormalizeName("Family", (TagType)99));

    [Theory]
    [InlineData(" Family ", "Family")]
    [InlineData("  Åäö 日本  ", "Åäö 日本")]
    [InlineData("family", "family")]
    public void Normalization_trims_without_changing_user_text_or_case(string input, string expected) => Assert.Equal(expected, TagRules.NormalizeName(input, TagType.Person));
}
