using System.Diagnostics;
using System.Reflection.PortableExecutable;
using PhotoArchive.App.Review;

namespace PhotoArchive.IntegrationTests;

public sealed class DesktopLaunchTests
{
    private static string Executable => Path.ChangeExtension(typeof(AboutViewModel).Assembly.Location, ".exe");

    [Fact]
    public void Windows_app_uses_the_GUI_subsystem_and_contains_native_resources()
    {
        using var stream = File.OpenRead(Executable);
        using var image = new PEReader(stream);
        Assert.Equal(Subsystem.WindowsGui, image.PEHeaders.PEHeader!.Subsystem);
        Assert.True(image.PEHeaders.PEHeader.ResourceTableDirectory.Size > 0);
    }

    [Theory]
    [InlineData("--verify-workflows")]
    [InlineData("--verify-local-update")]
    [InlineData("--verify-update-completed")]
    [InlineData("--verify-runtime", "unused", "extra")]
    public async Task Invalid_diagnostic_arguments_exit_without_opening_a_window(params string[] arguments)
    {
        var start = new ProcessStartInfo(Executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(2, process.ExitCode);
            Assert.Empty(await output);
            Assert.Contains("Usage:", await error);
        }
        finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
    }

    [Theory]
    [InlineData("--veloapp-install")]
    [InlineData("--veloapp-updated")]
    public async Task Installer_lifecycle_commands_exit_without_loading_the_GUI(string command)
    {
        var start = new ProcessStartInfo(Executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(command);
        start.ArgumentList.Add("1.0.0-beta.1");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(process.ExitCode == 0, await output + await error);
        }
        finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
    }
}
