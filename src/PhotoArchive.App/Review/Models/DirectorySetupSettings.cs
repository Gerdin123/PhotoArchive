namespace PhotoArchive.App.Review;

public sealed record DirectorySetupSettings(
    string? InputRoot,
    string? OutputRoot,
    string? DatabasePath,
    PreprocessorEngine? PreprocessorEngine = null,
    int ExternalPreprocessorTimeoutMinutes = DirectorySetupSettings.DefaultExternalPreprocessorTimeoutMinutes,
    string? Language = null,
    bool IsArchivePanelExpanded = false,
    bool IsFilterPanelExpanded = true,
    int PhotoCardSizePercent = 100)
{
    public const int DefaultExternalPreprocessorTimeoutMinutes = 30;
    public const decimal MaximumExternalPreprocessorTimeoutMinutes = (uint.MaxValue - 1) / 60_000;

    public static bool IsValidExternalPreprocessorTimeout(decimal minutes) =>
        minutes is >= 1 and <= MaximumExternalPreprocessorTimeoutMinutes && minutes == decimal.Truncate(minutes);
}
