using PhotoArchive.Core.Domain;
using PhotoArchive.Infrastructure.Persistence;
using System.Collections.ObjectModel;
using System.Windows.Input;

namespace PhotoArchive.App.Review;

public sealed class EditPageViewModel : ObservableViewModel
{
    private readonly PhotoReviewRepository repository;
    private readonly Guid photoId;
    private readonly Action<string> setStatus;
    private readonly Func<Task> hiddenAsync;
    private readonly Func<Task> releaseMediaAsync;
    private readonly Action resumeMedia;
    private string titleText = string.Empty;
    private string dateText = string.Empty;
    private string tagNameText = string.Empty;
    private TagType selectedTagType = TagType.Custom;
    private ReviewPhoto? selectedCanonicalPhoto;
    private string metadataText = string.Empty;
    private bool isMetadataExpanded = true;
    private bool isRelatedExpanded = true;
    private string feedback = string.Empty;
    private bool isEmbeddedWriteConfirmationVisible;
    private bool isMetadataWriteBusy;
    private bool isTagManagerVisible;
    private bool isFileMutationBusy;
    private ReviewPreviewState previewState = ReviewPreviewState.Placeholder("No preview", string.Empty);

    public EditPageViewModel(
        PhotoReviewRepository repository,
        ReviewPhoto photo,
        IReadOnlyList<ReviewPhoto> canonicalOptions,
        Action<string>? setStatus = null,
        Func<Task>? hiddenAsync = null,
        Func<Task>? releaseMediaAsync = null,
        Action? resumeMedia = null)
    {
        this.repository = repository;
        this.setStatus = setStatus ?? (_ => { });
        this.hiddenAsync = hiddenAsync ?? (() => Task.CompletedTask);
        this.releaseMediaAsync = releaseMediaAsync ?? (() => Task.CompletedTask);
        this.resumeMedia = resumeMedia ?? (() => { });
        photoId = photo.Id;
        TagManager = new TagManagerViewModel(new SqliteTagRepository(repository.DatabasePath), () => LoadDetailsAsync(preserveEdits: true), () => IsTagManagerVisible = false);
        ManageTagsCommand = new AsyncRelayCommand(_ => OpenTagManagerAsync());
        CanonicalOptions = new ObservableCollection<ReviewPhoto>(canonicalOptions);
        SaveTitleCommand = new AsyncRelayCommand(_ => SaveTitleWithStatusAsync());
        SaveDateCommand = new AsyncRelayCommand(_ => CorrectDateWithStatusAsync());
        AddTagCommand = new AsyncRelayCommand(_ => AddTagWithStatusAsync());
        WriteImageMetadataCommand = new AsyncRelayCommand(_ => WriteImageMetadataWithStatusAsync());
        RequestEmbeddedWriteCommand = new RelayCommand(_ =>
        {
            if (CanWriteEmbeddedMetadata) { IsMetadataExportExpanded = true; IsEmbeddedWriteConfirmationVisible = true; }
        });
        CancelEmbeddedWriteCommand = new RelayCommand(_ => IsEmbeddedWriteConfirmationVisible = false);
        ConfirmEmbeddedWriteCommand = new AsyncRelayCommand(async _ =>
        {
            if (!IsEmbeddedWriteConfirmationVisible || !CanWriteEmbeddedMetadata) return;
            IsEmbeddedWriteConfirmationVisible = false;
            ReportFeedback(await WriteMetadataAsync(embedded: true));
        });
        MarkDuplicateCommand = new AsyncRelayCommand(_ => MarkDuplicateWithStatusAsync());
        SoftDeleteCommand = new AsyncRelayCommand(_ => SoftDeleteWithStatusAsync());
        RestoreCommand = new AsyncRelayCommand(_ => MutateFileWithStatusAsync(restore: true));
        ToggleMetadataCommand = new RelayCommand(_ =>
        {
            isMetadataExpanded = !isMetadataExpanded;
            NotifyPanelState();
        });
        ToggleRelatedCommand = new RelayCommand(_ =>
        {
            isRelatedExpanded = !isRelatedExpanded;
            NotifyPanelState();
        });
    }

    public ObservableCollection<TagRowItem> CurrentTags { get; } = [];
    public ObservableCollection<ReviewPhoto> NearbyPhotos { get; } = [];
    public ObservableCollection<RelatedReviewPhoto> RelatedPhotos { get; } = [];
    public ObservableCollection<ReviewPhoto> DuplicateGroup { get; } = [];
    public ObservableCollection<ReviewPhoto> CanonicalOptions { get; }
    public IReadOnlyList<TagType> TagTypes { get; } = Enum.GetValues<TagType>();
    public ICommand SaveTitleCommand { get; }
    public ICommand SaveDateCommand { get; }
    public ICommand AddTagCommand { get; }
    public ICommand WriteImageMetadataCommand { get; }
    public ICommand ManageTagsCommand { get; }
    public TagManagerViewModel TagManager { get; }
    public bool IsTagManagerVisible { get => isTagManagerVisible; private set { if (SetProperty(ref isTagManagerVisible, value)) OnPropertyChanged(nameof(CanUsePhotoActions)); } }
    public bool CanUsePhotoActions => !isTagManagerVisible && !isFileMutationBusy && !isMetadataWriteBusy;
    public bool IsDeleted => Photo?.Status == ArchiveFileStatus.Deleted;
    public ICommand RestoreCommand { get; }
    public ICommand RequestEmbeddedWriteCommand { get; }
    public ICommand CancelEmbeddedWriteCommand { get; }
    public ICommand ConfirmEmbeddedWriteCommand { get; }
    public bool CanWriteMetadata => !isMetadataWriteBusy && !isFileMutationBusy && Photo is { MediaKind: MediaKind.SupportedImage, CurrentPath: { } path } photo
        && photo.Status != ArchiveFileStatus.Deleted && !string.Equals(path, photo.OriginalPath, StringComparison.OrdinalIgnoreCase);
    public bool CanWriteEmbeddedMetadata => CanWriteMetadata && new[] { ".jpg", ".jpeg" }.Contains(Path.GetExtension(Photo!.CurrentPath), StringComparer.OrdinalIgnoreCase);
    private bool isMetadataExportExpanded;
    public bool IsMetadataExportExpanded { get => isMetadataExportExpanded; set => SetProperty(ref isMetadataExportExpanded, value); }
    public bool IsEmbeddedWriteConfirmationVisible
    {
        get => isEmbeddedWriteConfirmationVisible;
        private set => SetProperty(ref isEmbeddedWriteConfirmationVisible, value);
    }
    public ICommand MarkDuplicateCommand { get; }
    public ICommand SoftDeleteCommand { get; }
    public ICommand ToggleMetadataCommand { get; }
    public ICommand ToggleRelatedCommand { get; }
    public bool IsMetadataExpanded => isMetadataExpanded;
    public bool IsRelatedExpanded => isRelatedExpanded;
    public bool IsMetadataCollapsed => !isMetadataExpanded;
    public bool IsRelatedCollapsed => !isRelatedExpanded;
    public bool HasCollapsedPanels => IsMetadataCollapsed || IsRelatedCollapsed;
    public bool IsDateSaved => Feedback == "Date saved in the archive.";
    public bool HasGeneralFeedback => HasFeedback && !IsDateSaved;
    public string SavedDateForExport => $"Saved date used for export: {DisplayTakenDate}";
    public bool HasManagedCopy => Photo is { CurrentPath: { Length: > 0 } path } &&
        !string.Equals(path, Photo.OriginalPath, StringComparison.OrdinalIgnoreCase);
    public string FileActionDescription => IsDeleted
        ? "Restore this file to the archive."
        : HasManagedCopy
            ? "A safe managed copy moves to Deleted. The archive entry is hidden."
            : "Hide this entry in the archive. The original stays in place.";
    public string Feedback => feedback;
    public bool HasFeedback => !string.IsNullOrEmpty(feedback);
    public ReviewPhotoDetails? Details { get; private set; }
    public ReviewPhoto? Photo => Details?.Photo;
    public IReadOnlyList<ReviewMetadataRow> MetadataRows { get; private set; } = [];
    public string DisplayTakenDate => FormatDisplayDate(Photo);
    public string CameraText => string.Join(" ", new[] { Details?.Metadata?.CameraMake, Details?.Metadata?.CameraModel }
        .Where(value => !string.IsNullOrWhiteSpace(value)));
    public string DimensionsText => Details?.Metadata is { Width: { } width, Height: { } height } ? $"{width} × {height}" : string.Empty;

    private void NotifyPanelState()
    {
        OnPropertyChanged(nameof(IsMetadataExpanded));
        OnPropertyChanged(nameof(IsRelatedExpanded));
        OnPropertyChanged(nameof(IsMetadataCollapsed));
        OnPropertyChanged(nameof(IsRelatedCollapsed));
        OnPropertyChanged(nameof(HasCollapsedPanels));
    }

    private void ReportFeedback(string message)
    {
        feedback = message;
        OnPropertyChanged(nameof(Feedback));
        OnPropertyChanged(nameof(HasFeedback));
        OnPropertyChanged(nameof(IsDateSaved));
        OnPropertyChanged(nameof(HasGeneralFeedback));
        setStatus(message);
    }

    public string TitleText
    {
        get => titleText;
        set => SetProperty(ref titleText, value);
    }

    public string DateText
    {
        get => dateText;
        set => SetProperty(ref dateText, value);
    }

    public string TagNameText
    {
        get => tagNameText;
        set => SetProperty(ref tagNameText, value);
    }

    public TagType SelectedTagType
    {
        get => selectedTagType;
        set => SetProperty(ref selectedTagType, value);
    }

    public ReviewPhoto? SelectedCanonicalPhoto
    {
        get => selectedCanonicalPhoto;
        set => SetProperty(ref selectedCanonicalPhoto, value);
    }

    public string MetadataText
    {
        get => metadataText;
        private set => SetProperty(ref metadataText, value);
    }

    public ReviewPreviewState PreviewState
    {
        get => previewState;
        private set => SetProperty(ref previewState, value);
    }

    public async Task<bool> InitializeAsync()
    {
        await LoadDetailsAsync();
        return Details is not null;
    }

    public async Task OpenTagManagerAsync()
    {
        try { await TagManager.RefreshAsync(); IsTagManagerVisible = true; }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            Diagnostics.AppLog.Current.Error(nameof(EditPageViewModel), "Tag manager could not be opened.", exception);
            ReportFeedback("Tag manager could not be opened. Review the application log and retry.");
        }
    }

    public async Task<string> CorrectDateAsync(string? dateText)
    {
        if (IsDeleted) return "Restore this file before changing its date.";
        if (!DateTimeOffset.TryParse(dateText, out var date))
        {
            return "Invalid date.";
        }

        await repository.CorrectTakenDateAsync(photoId, date, string.Empty);
        await LoadDetailsAsync();
        return "Date saved.";
    }

    public async Task<string> SaveTitleAsync(string? title)
    {
        await repository.UpdateTitleAsync(photoId, title);
        await LoadDetailsAsync();
        return "Title saved.";
    }

    public async Task<string?> AddTagAsync(string? tagName, TagType tagType)
    {
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return null;
        }

        await repository.AddTagAsync(photoId, tagName, tagType);
        await LoadDetailsAsync();
        return "Tag added.";
    }

    public async Task<string> RemoveTagAsync(Tag tag)
    {
        await repository.RemoveTagAsync(photoId, tag.Id);
        await LoadDetailsAsync();
        return "Tag removed.";
    }

    public Task<string> WriteImageMetadataAsync() => WriteMetadataAsync(embedded: false);

    private async Task<string> WriteMetadataAsync(bool embedded)
    {
        if (isMetadataWriteBusy) return "Metadata write-back is already running.";
        isMetadataWriteBusy = true;
        OnPropertyChanged(nameof(CanUsePhotoActions));
        OnPropertyChanged(nameof(CanWriteMetadata));
        OnPropertyChanged(nameof(CanWriteEmbeddedMetadata));
        try
        {
            if (embedded) await repository.WriteEmbeddedImageMetadataAsync(photoId, confirmed: true);
            else await repository.WriteImageMetadataAsync(photoId);
            return embedded ? "EXIF and XMP written to the managed JPEG. A verified backup was retained." : "Saved metadata written to an XMP sidecar.";
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
            or NotSupportedException or TimeoutException or System.Xml.XmlException or System.ComponentModel.Win32Exception or Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            return "Metadata could not be written. Review the operation log; backups were retained.";
        }
        finally
        {
            isMetadataWriteBusy = false;
            OnPropertyChanged(nameof(CanUsePhotoActions));
            OnPropertyChanged(nameof(CanWriteMetadata));
            OnPropertyChanged(nameof(CanWriteEmbeddedMetadata));
        }
    }

    public async Task<string?> MarkDuplicateAsync(ReviewPhoto? canonical)
    {
        if (IsDeleted || canonical?.Status == ArchiveFileStatus.Deleted) return "Restore deleted files before marking duplicates.";
        if (canonical is null || canonical.Id == photoId)
        {
            return null;
        }

        await repository.MarkDuplicateAsync(photoId, canonical.Id);
        await LoadDetailsAsync();
        return "Duplicate marked.";
    }

    public async Task<string> HideAsync()
    {
        return await SoftDeleteAsync();
    }

    public async Task<string> SoftDeleteAsync()
    {
        return (await MutateFileAsync(restore: false)).Message;
    }

    private async Task CorrectDateWithStatusAsync()
    {
        var result = await CorrectDateAsync(DateText);
        ReportFeedback(result == "Date saved." ? "Date saved in the archive." : result);
    }

    private async Task SaveTitleWithStatusAsync()
    {
        ReportFeedback(await SaveTitleAsync(TitleText));
    }

    private async Task AddTagWithStatusAsync()
    {
        var status = await AddTagAsync(TagNameText, SelectedTagType);
        if (status is null)
        {
            return;
        }

        TagNameText = string.Empty;
        ReportFeedback(status);
    }

    private async Task WriteImageMetadataWithStatusAsync()
    {
        ReportFeedback(await WriteImageMetadataAsync());
    }

    private async Task MarkDuplicateWithStatusAsync()
    {
        var status = await MarkDuplicateAsync(SelectedCanonicalPhoto);
        if (status is not null)
        {
            ReportFeedback(status);
        }
    }

    private async Task SoftDeleteWithStatusAsync()
    {
        await MutateFileWithStatusAsync(restore: false);
    }

    private async Task<ArchiveFileMutationResult> MutateFileAsync(bool restore)
    {
        if (isFileMutationBusy) return new(false, false, "A file review action is already running.");
        isFileMutationBusy = true;
        OnPropertyChanged(nameof(CanUsePhotoActions));
        try
        {
            await releaseMediaAsync();
            return restore ? await repository.RestoreAsync(photoId) : await repository.DeleteWithResultAsync(photoId);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException
            or Microsoft.Data.Sqlite.SqliteException or Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            Diagnostics.AppLog.Current.Error(nameof(EditPageViewModel), "File review action failed.", exception);
            return new(false, false, restore ? "The deleted copy could not be restored. Review the operation log." : "The managed copy could not be moved. No file was deleted.");
        }
        finally { isFileMutationBusy = false; OnPropertyChanged(nameof(CanUsePhotoActions)); }
    }

    private async Task MutateFileWithStatusAsync(bool restore)
    {
        var result = await MutateFileAsync(restore);
        ReportFeedback(result.Message);
        if (result.Succeeded && result.Changed) await hiddenAsync();
        else resumeMedia();
    }

    private async Task RemoveTagWithStatusAsync(Tag tag)
    {
        ReportFeedback(await RemoveTagAsync(tag));
    }

    private async Task LoadDetailsAsync(bool preserveEdits = false)
    {
        var edits = (TitleText, DateText, TagNameText, SelectedTagType);
        Details = await repository.GetDetailsAsync(photoId);
        MetadataRows = Details is null ? [] : BuildMetadataRows(Details);
        MetadataText = Details is null ? string.Empty : BuildMetadataText(Details);
        OnPropertyChanged(nameof(MetadataRows));
        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(Photo));
        OnPropertyChanged(nameof(IsDeleted));
        IsEmbeddedWriteConfirmationVisible = false;
        OnPropertyChanged(nameof(CanWriteMetadata));
        OnPropertyChanged(nameof(CanWriteEmbeddedMetadata));
        OnPropertyChanged(nameof(DisplayTakenDate));
        OnPropertyChanged(nameof(CameraText));
        OnPropertyChanged(nameof(DimensionsText));

        if (Details is null)
        {
            return;
        }

        var current = Details.Photo;
        TitleText = current.Title ?? string.Empty;
        OnPropertyChanged(nameof(SavedDateForExport));
        OnPropertyChanged(nameof(FileActionDescription));
        DateText = current.InferredTakenDate?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? string.Empty;
        Replace(CurrentTags, Details.Tags.Select(tag => new TagRowItem(tag, new AsyncRelayCommand(_ => RemoveTagWithStatusAsync(tag)))));
        Replace(NearbyPhotos, Details.NearbyPhotos);
        Replace(RelatedPhotos, Details.RelatedPhotos);
        Replace(DuplicateGroup, Details.DuplicateGroup);
        PreviewState = BuildPreviewState(current);
        if (preserveEdits) (TitleText, DateText, TagNameText, SelectedTagType) = edits;
    }

    private static ReviewPreviewState BuildPreviewState(ReviewPhoto current)
    {
        var path = current.CurrentPath ?? current.OriginalPath;
        if (current.MediaKind is MediaKind.SupportedVideo)
        {
            return ReviewPreviewState.Video(path, current.ThumbnailPath);
        }

        if (!File.Exists(path) || current.MediaKind is not MediaKind.SupportedImage)
        {
            return ReviewPreviewState.Placeholder("No preview", path);
        }

        return ReviewPreviewState.Image(current, path);
    }

    private static void Replace<T>(ObservableCollection<T> collection, IEnumerable<T> values)
    {
        collection.Clear();
        foreach (var value in values)
        {
            collection.Add(value);
        }
    }

    private static string BuildMetadataText(ReviewPhotoDetails details)
    {
        var rows = BuildMetadataRows(details);
        return string.Join(Environment.NewLine, rows.Take(2).Select(row => row.Value)
            .Concat(rows.Skip(2).Select(row => $"{row.Label}: {row.Value}")));
    }

    private static IReadOnlyList<ReviewMetadataRow> BuildMetadataRows(ReviewPhotoDetails details)
    {
        var metadata = details.Metadata;
        var camera = string.Join(
            " ",
            new[] { metadata?.CameraMake, metadata?.CameraModel }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (string.IsNullOrWhiteSpace(camera))
        {
            camera = "-";
        }

        return
        [
            new("Filename", details.Photo.OriginalFileName),
            new("Path", details.Photo.CurrentPath ?? details.Photo.OriginalPath),
            new("Status", details.Photo.Status.ToString(), true),
            new("Kind", details.Photo.MediaKind.ToString(), true),
            new("Title", details.Photo.Title ?? "-"),
            new("Date", FormatDisplayDate(details.Photo), true),
            new("Confidence", details.Photo.DateConfidence.ToString(), true),
            new("Camera", camera),
            new("Size", $"{metadata?.Width?.ToString() ?? "-"} x {metadata?.Height?.ToString() ?? "-"}"),
            new("Hash", details.Photo.Sha256Hash ?? "-")
        ];
    }

    private static string FormatDisplayDate(ReviewPhoto? photo) =>
        photo?.InferredTakenDate?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "Unknown";
}

public sealed record ReviewMetadataRow(string Label, string Value, bool IsTerm = false);

public sealed record TagRowItem(Tag Tag, ICommand RemoveCommand)
{
    public string Name => Tag.Name;
}

public enum ReviewPreviewKind
{
    Image,
    Video,
    Placeholder
}

public sealed record ReviewPreviewState(
    ReviewPreviewKind Kind,
    ReviewPhoto? Photo,
    string Path,
    string? ThumbnailPath,
    string PlaceholderTitle)
{
    public static ReviewPreviewState Image(ReviewPhoto photo, string path)
    {
        return new ReviewPreviewState(ReviewPreviewKind.Image, photo, path, null, string.Empty);
    }

    public static ReviewPreviewState Video(string path, string? thumbnailPath)
    {
        return new ReviewPreviewState(ReviewPreviewKind.Video, null, path, thumbnailPath, string.Empty);
    }

    public static ReviewPreviewState Placeholder(string title, string path)
    {
        return new ReviewPreviewState(ReviewPreviewKind.Placeholder, null, path, null, title);
    }
}
