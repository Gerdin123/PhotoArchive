using System.Reflection;
using PhotoArchive.Core;
using PhotoArchive.Core.Preprocessing;

namespace PhotoArchive.Core.Tests;

public sealed class ApplicationVersionTests
{
    [Fact]
    public void Default_preprocessing_version_matches_the_running_assembly_without_commit_metadata()
    {
        var information = typeof(ApplicationVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Assert.Equal(information.Split('+')[0], new PreprocessingSettings("input", "output", false).AppVersion);
        Assert.DoesNotContain("+", ApplicationVersion.Current);
        Assert.Matches(@"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$", ApplicationVersion.Current);
    }

    [Theory]
    [InlineData("0.1.0")]
    [InlineData("1.0.0-beta.2")]
    public void Explicit_manifest_versions_remain_available_for_legacy_import_and_fixtures(string version)
    {
        Assert.Equal(version, new PreprocessingSettings("input", "output", false, AppVersion: version).AppVersion);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Empty_version_uses_release_identity(string version)
    {
        Assert.Equal(ApplicationVersion.Current,
            new PreprocessingSettings("input", "output", false, AppVersion: version).AppVersion);
    }
}
