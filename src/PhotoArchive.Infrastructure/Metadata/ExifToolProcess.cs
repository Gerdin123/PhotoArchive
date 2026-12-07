using System.Diagnostics;
using System.Text;

namespace PhotoArchive.Infrastructure.Metadata;

public static class ExifToolProcess
{
    public static string ResolveExecutable(string? executable = null, string? baseDirectory = null)
    {
        if (executable is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(executable);
            return executable;
        }

        var root = Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory);
        var directory = Path.Combine(root, "tools", "exiftool");
        var name = OperatingSystem.IsWindows() ? "exiftool.exe" : "exiftool";
        // A damaged packaged install must not silently use an unrelated PATH tool.
        return Directory.Exists(directory) || File.Exists(Path.Combine(root, "release-manifest.json"))
            ? Path.Combine(directory, name)
            : "exiftool";
    }

    public static ProcessStartInfo CreateStartInfo(string? executable = null, string? baseDirectory = null)
    {
        var info = new ProcessStartInfo(ResolveExecutable(executable, baseDirectory))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        // Standard EXIF/XMP operations must not execute a machine/user Perl config.
        info.ArgumentList.Add("-config");
        info.ArgumentList.Add(string.Empty);
        if (OperatingSystem.IsWindows())
        {
            info.Environment["LC_ALL"] = "C";
            info.Environment["LC_CTYPE"] = "C";
            info.Environment["LANG"] = "C";
        }
        return info;
    }
}
