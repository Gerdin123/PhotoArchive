using LibVLCSharp.Shared;

namespace PhotoArchive.App.Review;

internal static class LibVlcInitializer
{
    private static readonly object SyncRoot = new();
    private static bool initialized;

    public static void EnsureInitialized()
    {
        if (initialized)
        {
            return;
        }

        lock (SyncRoot)
        {
            if (initialized)
            {
                return;
            }

            LibVLCSharp.Shared.Core.Initialize();
            initialized = true;
        }
    }
}
