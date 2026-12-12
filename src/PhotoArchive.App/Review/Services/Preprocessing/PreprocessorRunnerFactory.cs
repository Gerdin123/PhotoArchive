using PhotoArchive.App.Diagnostics;

namespace PhotoArchive.App.Review;

public sealed class PreprocessorRunnerFactory
{
    private readonly IApplicationLogger logger;
    private readonly IVideoThumbnailService videoThumbnailService;

    public PreprocessorRunnerFactory(
        IApplicationLogger logger,
        IVideoThumbnailService videoThumbnailService)
    {
        this.logger = logger;
        this.videoThumbnailService = videoThumbnailService;
    }

    public IPreprocessorRunner Create(PreprocessorEngine engine)
    {
        return engine switch
        {
            PreprocessorEngine.CSharpInProcess => new CSharpInProcessPreprocessorRunner(logger, videoThumbnailService),
            _ => throw new InvalidOperationException($"Unsupported preprocessor: {engine}.")
        };
    }
}
