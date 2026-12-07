using System.Diagnostics;
using PhotoArchive.App.Diagnostics;
using PhotoArchive.App.Review;
using PhotoArchive.Core;
using PhotoArchive.Infrastructure;
using PhotoArchive.Infrastructure.Persistence;

namespace PhotoArchive.IntegrationTests;

public sealed class InstallationBoundaryTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("photoarchive-install-boundary-").FullName;

    [Fact]
    public void Stable_package_identity_does_not_change_existing_data_settings_log_or_database_paths()
    {
        Assert.Equal("PhotoArchive.Desktop", ProductIdentity.InstallerPackageId);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local)) local = Path.GetTempPath();
        var data = Path.Combine(local, "PhotoArchive");
        Assert.Equal(data, ApplicationStoragePaths.GetUserDataRoot());
        Assert.Equal(Path.Combine(data, "settings.json"), DirectorySetupSettingsStore.GetDefaultSettingsPath());
        Assert.Equal(Path.Combine(data, "Logs"), AppLog.GetDefaultLogDirectory());
        Assert.Equal(Path.Combine(data, "photoarchive.db"), DirectorySetupDefaults.GetFallbackDatabasePath());
        Assert.NotEqual(data, ApplicationStoragePaths.GetDefaultInstallationRoot());
    }

    [Theory]
    [InlineData("custom")]
    [InlineData("custom/current/archive.db")]
    [InlineData("custom/packages/archive")]
    [InlineData("local/PhotoArchive.Desktop")]
    [InlineData("local/PhotoArchive.Desktop/data/archive.db")]
    public void Program_or_default_installation_paths_are_refused(string relative)
    {
        Assert.Throws<InvalidOperationException>(() => ApplicationStoragePaths.RequireOutsideInstallation(
            Path.Combine(root, relative), Path.Combine(root, "custom", "current"), Path.Combine(root, "local", "PhotoArchive.Desktop")));
    }

    [Theory]
    [InlineData("local/PhotoArchive/archive.db")]
    [InlineData("local/PhotoArchive.Desktop-backup/archive.db")]
    [InlineData("archives/archive.db")]
    public void Separate_user_data_and_prefix_siblings_remain_valid(string relative)
    {
        ApplicationStoragePaths.RequireOutsideInstallation(Path.Combine(root, relative), Path.Combine(root, "custom", "current"), Path.Combine(root, "local", "PhotoArchive.Desktop"));
    }

    [Fact]
    public void Database_factory_refuses_program_directory_before_creating_a_file()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "must-not-be-created.db");
        Assert.Throws<InvalidOperationException>(() => PhotoArchiveDbContextFactory.Create(path));
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(@"\\?\C:\PhotoArchive\archive.db")]
    [InlineData(@"\\.\C:\PhotoArchive\archive.db")]
    [InlineData(@"C:\PhotoArchive\archive.db:alternate")]
    [InlineData(@"C:\PhotoArchive.\archive.db")]
    [InlineData(@"C:\PhotoArchive \archive.db")]
    public void Ambiguous_Windows_names_cannot_bypass_installation_boundaries(string path)
    {
        Assert.Throws<InvalidDataException>(() => ApplicationStoragePaths.RequireOutsideInstallation(path));
    }

    [Fact]
    public async Task Junction_aliases_cannot_redirect_database_or_backup_mutations()
    {
        var target = Path.Combine(root, "preserve");
        Directory.CreateDirectory(target);
        var marker = Path.Combine(target, "marker.txt");
        await File.WriteAllTextAsync(marker, "preserve");
        var link = Path.Combine(root, "DatabaseBackups");
        var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(process.ExitCode == 0, await output + await error);
            Assert.Throws<IOException>(() => PhotoArchiveDbContextFactory.Create(Path.Combine(link, "archive.db")));
            await Assert.ThrowsAsync<IOException>(() => new DatabaseUpgradeService().EnsureReadyAsync(Path.Combine(root, "archive.db")));
            Assert.Equal("preserve", await File.ReadAllTextAsync(marker));
            Assert.Single(Directory.GetFiles(target));
        }
        finally
        {
            if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); }
            if (Directory.Exists(link)) Directory.Delete(link);
        }
    }

    public void Dispose() => Directory.Delete(root, true);
}
