using System.Reflection;

namespace PhotoArchive.Core;

public static class ApplicationVersion
{
    // Informational versions can append the source commit; manifests use the release version.
    public static string Current { get; } = typeof(ApplicationVersion).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
        .InformationalVersion.Split('+')[0];
}
