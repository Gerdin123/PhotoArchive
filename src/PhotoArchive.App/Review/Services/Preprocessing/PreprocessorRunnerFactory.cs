using PhotoArchive.App.Diagnostics;

namespace PhotoArchive.App.Review;

public sealed class PreprocessorRunnerFactory
{
    private readonly IApplicationLogger logger;
    private readonly IVideoThumbnailService videoThumbnailService;
    private readonly TimeSpan externalPreprocessorTimeout;

    public PreprocessorRunnerFactory(
        IApplicationLogger logger,
        IVideoThumbnailService videoThumbnailService,
        TimeSpan externalPreprocessorTimeout)
    {
        this.logger = logger;
        this.videoThumbnailService = videoThumbnailService;
        this.externalPreprocessorTimeout = externalPreprocessorTimeout;
    }

    public IPreprocessorRunner Create(PreprocessorEngine engine)
    {
        return engine switch
        {
            PreprocessorEngine.CSharpInProcess => new CSharpInProcessPreprocessorRunner(logger, videoThumbnailService),
            PreprocessorEngine.CSharpCli => new CSharpCliPreprocessorRunner(logger, externalPreprocessorTimeout),
            PreprocessorEngine.RustCli or PreprocessorEngine.RustGrouped or PreprocessorEngine.RustQueued => new RustCliPreprocessorRunner(logger, externalPreprocessorTimeout, engine),
            _ => throw new InvalidOperationException($"Unsupported preprocessor: {engine}.")
        };
    }
}
