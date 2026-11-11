using PhotoArchive.Infrastructure.Manifest;

namespace PhotoArchive.App.Review;

public sealed record PreprocessingPreview(string ManifestPath, PreprocessingManifest Manifest, bool ReplacingArchive);
