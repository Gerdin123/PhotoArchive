using System.Collections.ObjectModel;
using System.Windows.Input;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;

namespace PhotoArchive.App.Review;

public sealed class TagManagerViewModel : ObservableViewModel
{
    private readonly ITagRepository repository;
    private readonly Func<Task> changed;
    private TagManagerItem? selectedTag;
    private TagManagerItem? mergeTarget;
    private string nameText = string.Empty;
    private TagType selectedType;
    private string feedback = string.Empty;
    private bool isBusy;
    private TagChangeRequest? pending;

    public TagManagerViewModel(ITagRepository repository, Func<Task> changed, Action close)
    {
        this.repository = repository;
        this.changed = changed;
        SaveCommand = new AsyncRelayCommand(_ => RunAsync(async () =>
        {
            var source = SelectedTag ?? throw new InvalidOperationException("Select a tag first.");
            await repository.SaveAsync(new Tag { Id = source.Id, Name = NameText, Type = SelectedType });
        }, "Tag updated across the archive."));
        RequestMergeCommand = new RelayCommand(_ =>
        {
            if (SelectedTag is null || MergeTarget is null || SelectedTag.Id == MergeTarget.Id) { Feedback = "Select two different tags to merge."; return; }
            pending = new(SelectedTag, MergeTarget);
            NotifyConfirmation();
        });
        RequestDeleteCommand = new RelayCommand(_ =>
        {
            if (SelectedTag is null) { Feedback = "Select a tag first."; return; }
            pending = new(SelectedTag, null);
            NotifyConfirmation();
        });
        CancelChangeCommand = new RelayCommand(_ => ClearPending());
        ConfirmChangeCommand = new AsyncRelayCommand(async _ =>
        {
            var request = pending;
            if (request is null || IsBusy) return;
            ClearPending();
            await RunAsync(() => request.Destination is { } destination
                ? repository.MergeAsync(request.Source.Id, destination.Id, confirmed: true)
                : repository.DeleteAsync(request.Source.Id, confirmed: true),
                request.Destination is null ? "Tag removed from the archive." : "Tags merged across the archive.");
        });
        CloseCommand = new RelayCommand(_ => { if (!IsBusy) { ClearPending(); close(); } });
    }

    public ObservableCollection<TagManagerItem> Tags { get; } = [];
    public IReadOnlyList<TagType> Types { get; } = Enum.GetValues<TagType>();
    public IReadOnlyList<TagManagerItem> MergeTargets => Tags.Where(tag => tag.Id != SelectedTag?.Id).ToArray();
    public ICommand SaveCommand { get; }
    public ICommand RequestMergeCommand { get; }
    public ICommand RequestDeleteCommand { get; }
    public ICommand ConfirmChangeCommand { get; }
    public ICommand CancelChangeCommand { get; }
    public ICommand CloseCommand { get; }
    public TagManagerItem? SelectedTag
    {
        get => selectedTag;
        set
        {
            if (!SetProperty(ref selectedTag, value)) return;
            ClearPending();
            NameText = value?.Name ?? string.Empty;
            SelectedType = value?.Type ?? TagType.Custom;
            MergeTarget = null;
            OnPropertyChanged(nameof(MergeTargets));
            OnPropertyChanged(nameof(HasSelection));
        }
    }
    public TagManagerItem? MergeTarget { get => mergeTarget; set { if (SetProperty(ref mergeTarget, value)) ClearPending(); } }
    public string NameText { get => nameText; set { if (SetProperty(ref nameText, value)) ClearPending(); } }
    public TagType SelectedType { get => selectedType; set { if (SetProperty(ref selectedType, value)) ClearPending(); } }
    public string Feedback { get => feedback; private set => SetProperty(ref feedback, value); }
    public bool IsBusy { get => isBusy; private set => SetProperty(ref isBusy, value); }
    public bool HasSelection => SelectedTag is not null;
    public string ConfirmChangeLabel => IsMergeConfirmation ? "Merge tags" : "Confirm tag change";
    public string MergeConsequence => pending?.Destination is { } destination
        ? $"{pending.Source.Name} will be replaced by {destination.Name} on all affected photos. The remaining tag keeps the {destination.Type} type."
        : string.Empty;
    public bool IsConfirmationVisible => pending is not null;
    public bool IsMergeConfirmation => pending?.Destination is not null;
    public bool IsCrossTypeMerge => pending?.Destination is { } destination && destination.Type != pending.Source.Type;
    public string ConfirmationText => IsMergeConfirmation
        ? "Merge these tags for every photo in the archive? The source tag will be removed."
        : "Delete this tag and all its photo assignments? Saved metadata files will stay as they are.";
    public string ConfirmationSourceName => pending?.Source.Name ?? string.Empty;
    public string ConfirmationDestinationName => pending?.Destination?.Name ?? string.Empty;
    public TagType? ConfirmationDestinationType => pending?.Destination?.Type;

    public async Task RefreshAsync()
    {
        var id = SelectedTag?.Id;
        var tags = await repository.ListAsync();
        SelectedTag = null;
        Tags.Clear();
        foreach (var tag in tags) Tags.Add(new(tag.Id, tag.Name, tag.Type));
        SelectedTag = Tags.FirstOrDefault(tag => tag.Id == id);
        OnPropertyChanged(nameof(MergeTargets));
    }

    private async Task RunAsync(Func<Task> action, string success)
    {
        if (IsBusy) return;
        IsBusy = true;
        Feedback = string.Empty;
        ClearPending();
        var saved = false;
        try
        {
            await action();
            saved = true;
            await RefreshAsync();
            await changed();
            Feedback = success;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or DbUpdateException or IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Diagnostics.AppLog.Current.Error(nameof(TagManagerViewModel), "Archive-wide tag change failed.", exception);
            Feedback = saved ? "Tag changes were saved. Reopen this view to refresh its tags."
                : exception is TagCollisionException ? exception.Message
                : exception is ArgumentException ? "Enter a tag name and select a valid tag type."
                : exception is InvalidOperationException && exception.Message is "Select a tag first." or "Tag was not found." ? exception.Message
                : "Tag changes could not be saved. No archive-wide changes were applied.";
        }
        finally { IsBusy = false; }
    }

    private void ClearPending() { pending = null; NotifyConfirmation(); }
    private void NotifyConfirmation()
    {
        foreach (var property in new[] { nameof(IsConfirmationVisible), nameof(IsMergeConfirmation), nameof(IsCrossTypeMerge),
            nameof(MergeConsequence), nameof(ConfirmChangeLabel), nameof(ConfirmationText), nameof(ConfirmationSourceName), nameof(ConfirmationDestinationName), nameof(ConfirmationDestinationType) }) OnPropertyChanged(property);
    }
    private sealed record TagChangeRequest(TagManagerItem Source, TagManagerItem? Destination);
}

public sealed record TagManagerItem(Guid Id, string Name, TagType Type);
