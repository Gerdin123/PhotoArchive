using PhotoArchive.Infrastructure.Metadata;

namespace PhotoArchive.IntegrationTests;

public sealed class ExifToolResolutionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "photoarchive-tools-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Development_layout_retains_PATH_compatibility()
    {
        Assert.Equal("exiftool", ExifToolProcess.ResolveExecutable(baseDirectory: root));
    }

    [Fact]
    public void Packaged_layout_resolves_relative_to_application_not_working_directory()
    {
        Directory.CreateDirectory(Path.Combine(root, "tools", "exiftool"));
        var expected = Path.Combine(root, "tools", "exiftool", OperatingSystem.IsWindows() ? "exiftool.exe" : "exiftool");
        File.WriteAllText(expected, "fixture");
        Assert.Equal(expected, ExifToolProcess.ResolveExecutable(baseDirectory: root));
        Assert.True(Path.IsPathFullyQualified(expected));
    }

    [Fact]
    public void Damaged_package_does_not_fall_back_to_developer_PATH()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "release-manifest.json"), "{}");
        Assert.NotEqual("exiftool", ExifToolProcess.ResolveExecutable(baseDirectory: root));
        Assert.False(File.Exists(ExifToolProcess.ResolveExecutable(baseDirectory: root)));
    }

    [Theory]
    [InlineData("custom-exiftool.exe")]
    [InlineData("C:/tool directory/日本語/exiftool.exe")]
    public void Explicit_override_is_preserved(string executable)
    {
        Assert.Equal(executable, ExifToolProcess.ResolveExecutable(executable, root));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Invalid_explicit_override_is_rejected(string executable)
    {
        Assert.Throws<ArgumentException>(() => ExifToolProcess.ResolveExecutable(executable, root));
    }

    [Fact]
    public void Child_process_is_hidden_with_redirected_UTF8_and_Windows_Perl_locale()
    {
        var info = ExifToolProcess.CreateStartInfo(baseDirectory: root);
        Assert.True(info.CreateNoWindow);
        Assert.False(info.UseShellExecute);
        Assert.True(info.RedirectStandardError);
        Assert.True(info.RedirectStandardOutput);
        Assert.Equal("utf-8", info.StandardOutputEncoding!.WebName);
        Assert.Equal(new[] { "-config", "" }, info.ArgumentList.ToArray());
        if (OperatingSystem.IsWindows()) Assert.Equal("C", info.Environment["LC_ALL"]);
    }

    [Fact]
    public async Task Production_probe_refuses_developer_PATH_as_installation_evidence()
    {
        Assert.Equal(1, await PhotoArchive.App.Diagnostics.ProductionRuntimeVerifier.RunAsync(null));
    }

    [Fact]
    public async Task Workflow_probe_refuses_existing_directories_without_changing_their_contents()
    {
        Directory.CreateDirectory(root);
        var existing = Path.Combine(root, "preserve.txt");
        await File.WriteAllTextAsync(existing, "preserve");
        Assert.Equal(1, await PhotoArchive.App.Diagnostics.ProductionWorkflowVerifier.RunAsync(root));
        Assert.Equal("preserve", await File.ReadAllTextAsync(existing));
        Assert.Single(Directory.GetFiles(root));
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
