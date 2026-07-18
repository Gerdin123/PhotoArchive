using PhotoArchive.Core.Domain;
using System.Collections.ObjectModel;
using System.Windows.Input;

namespace PhotoArchive.App.Review;

public sealed class HomePageViewModel : ObservableViewModel
{
    private const int DefaultPageSize = 24;

    private readonly PhotoReviewRepository repository;
    private readonly int pageSize;
    private readonly Action<ReviewPhoto?> selectionChanged;
    private readonly Func<ReviewPhoto?, Task> editAsync;
    private readonly List<TagOption> selectedTags = [];
    private IReadOnlyList<TagOption> tagOptions = [];
    private IReadOnlyList<ReviewPhoto> currentPhotos = [];
    private ReviewPhoto? selectedPhoto;
    private TagPickerItem? selectedTagCandidate;
    private bool areAdvancedFiltersVisible;
    private string? searchText;
    private string? year;
    private string? decade;
    private object? selectedStatusOption = "Any status";
    private bool noTagsOnly;
    private bool duplicatesOnly;
    private bool includeDuplicates;
    private bool includeUnsupported;
    private bool includeDeleted;
    private bool uncertainOrUnprocessedOnly;
    private string selectedMediaTypeOption = "All";
    private object? selectedSortModeOption = ReviewSortMode.DateAscending;
    private string pageText = string.Empty;

    public HomePageViewModel(
        PhotoReviewRepository repository,
        Action<ReviewPhoto?>? selectionChanged = null,
        Func<ReviewPhoto?, Task>? editAsync = null,
        int pageSize = DefaultPageSize)
    {
        this.repository = repository;
        this.selectionChanged = selectionChanged ?? (_ => { });
        this.editAsync = editAsync ?? (_ => Task.CompletedTask);
        this.pageSize = pageSize;
        ApplyFiltersCommand = new AsyncRelayCommand(_ => ApplyFiltersAsync());
        PreviousPageCommand = new AsyncRelayCommand(_ => PreviousPageAsync());
        NextPageCommand = new AsyncRelayCommand(_ => NextPageAsync());
        EditSelectedCommand = new AsyncRelayCommand(_ => this.editAsync(SelectedPhoto));
        ToggleAdvancedFiltersCommand = new RelayCommand(_ => AreAdvancedFiltersVisible = !AreAdvancedFiltersVisible);
    }

    public ObservableCollection<PhotoCardItem> PhotoItems { get; } = [];
    public ObservableCollection<TagPickerItem> AvailableTagOptions { get; } = [];
    public ObservableCollection<TagChipItem> SelectedTagItems { get; } = [];
    public IReadOnlyList<object> StatusOptions { get; } =
        new object[] { "Any status" }.Concat(Enum.GetValues<ArchiveFileStatus>().Cast<object>()).ToArray();
    public IReadOnlyList<ReviewSortMode> SortOptions { get; } = Enum.GetValues<ReviewSortMode>();
    public IReadOnlyList<string> MediaTypeOptions { get; } = ["All", "Images", "Videos"];
    public int PageNumber { get; private set; } = 1;
    public IReadOnlyList<TagOption> TagOptions => tagOptions;
    public IReadOnlyList<TagOption> SelectedTags => selectedTags;
    public IReadOnlyList<int> AvailableYears { get; private set; } = [];
    public IReadOnlyList<int> AvailableDecades { get; private set; } = [];
    public ICommand ApplyFiltersCommand { get; }
    public ICommand PreviousPageCommand { get; }
    public ICommand NextPageCommand { get; }
    public ICommand EditSelectedCommand { get; }
    public ICommand ToggleAdvancedFiltersCommand { get; }

    public IReadOnlyList<ReviewPhoto> CurrentPhotos
    {
        get => currentPhotos;
        private set => SetProperty(ref currentPhotos, value);
    }

    public ReviewPhoto? SelectedPhoto
    {
        get => selectedPhoto;
        private set => SetProperty(ref selectedPhoto, value);
    }

    public string PageText
    {
        get => pageText;
        private set => SetProperty(ref pageText, value);
    }

    public string AdvancedFiltersButtonText => AreAdvancedFiltersVisible ? "Hide advanced filters" : "Advanced filters";

    public bool AreAdvancedFiltersVisible
    {
        get => areAdvancedFiltersVisible;
        private set
        {
            if (SetProperty(ref areAdvancedFiltersVisible, value))
            {
                OnPropertyChanged(nameof(AdvancedFiltersButtonText));
            }
        }
    }

    public string? SearchText
    {
        get => searchText;
        set => SetProperty(ref searchText, value);
    }

    public string? Year
    {
        get => year;
        set => SetProperty(ref year, value);
    }

    public string? Decade
    {
        get => decade;
        set => SetProperty(ref decade, value);
    }

    public object? SelectedStatusOption
    {
        get => selectedStatusOption;
        set => SetProperty(ref selectedStatusOption, value);
    }

    public bool NoTagsOnly
    {
        get => noTagsOnly;
        set => SetProperty(ref noTagsOnly, value);
    }

    public bool DuplicatesOnly
    {
        get => duplicatesOnly;
        set => SetProperty(ref duplicatesOnly, value);
    }

    public bool IncludeDuplicates
    {
        get => includeDuplicates;
        set => SetProperty(ref includeDuplicates, value);
    }

    public bool IncludeUnsupported
    {
        get => includeUnsupported;
        set => SetProperty(ref includeUnsupported, value);
    }

    public bool IncludeDeleted
    {
        get => includeDeleted;
        set => SetProperty(ref includeDeleted, value);
    }

    public bool UncertainOrUnprocessedOnly
    {
        get => uncertainOrUnprocessedOnly;
        set => SetProperty(ref uncertainOrUnprocessedOnly, value);
    }

    public string SelectedMediaTypeOption
    {
        get => selectedMediaTypeOption;
        set => SetProperty(ref selectedMediaTypeOption, value);
    }

    public object? SelectedSortModeOption
    {
        get => selectedSortModeOption;
        set => SetProperty(ref selectedSortModeOption, value);
    }

    public TagPickerItem? SelectedTagCandidate
    {
        get => selectedTagCandidate;
        set
        {
            selectedTagCandidate = value;
            if (value is not null && AddSelectedTag(value.Tag))
            {
                RenderActiveTags();
                RefreshAvailableTagOptions();
            }

            selectedTagCandidate = null;
            OnPropertyChanged();
        }
    }

    public async Task InitializeAsync()
    {
        await InitializeAsync(BuildFilterState());
    }

    public async Task InitializeAsync(HomeFilterState filter)
    {
        await repository.InitializeAsync();
        await RefreshAsync(filter);
    }

    public async Task RefreshAsync()
    {
        await RefreshAsync(BuildFilterState());
    }

    public async Task RefreshAsync(HomeFilterState filter)
    {
        await LoadSuggestionsAsync();
        await LoadTagFilterAsync();
        await LoadPhotoPageAsync(filter);
        RenderViewState();
    }

    public async Task ApplyFiltersAsync()
    {
        await ApplyFiltersAsync(BuildFilterState());
    }

    public async Task ApplyFiltersAsync(HomeFilterState filter)
    {
        PageNumber = 1;
        await LoadPhotoPageAsync(filter);
        RenderLoadedPageState();
    }

    public async Task PreviousPageAsync()
    {
        await PreviousPageAsync(BuildFilterState());
    }

    public async Task PreviousPageAsync(HomeFilterState filter)
    {
        PageNumber = Math.Max(1, PageNumber - 1);
        await LoadPhotoPageAsync(filter);
        RenderLoadedPageState();
    }

    public async Task NextPageAsync()
    {
        await NextPageAsync(BuildFilterState());
    }

    public async Task NextPageAsync(HomeFilterState filter)
    {
        PageNumber++;
        await LoadPhotoPageAsync(filter);
        RenderLoadedPageState();
    }

    public IReadOnlyList<TagOption> GetAvailableTagOptions()
    {
        var selectedIds = selectedTags.Select(tag => tag.Id).ToHashSet();
        return tagOptions
            .Where(tag => !selectedIds.Contains(tag.Id))
            .ToList();
    }

    public bool AddSelectedTag(TagOption tag)
    {
        if (selectedTags.Any(selected => selected.Id == tag.Id))
        {
            return false;
        }

        selectedTags.Add(tag);
        return true;
    }

    public bool RemoveSelectedTag(Guid tagId)
    {
        return selectedTags.RemoveAll(tag => tag.Id == tagId) > 0;
    }

    public void SelectPhoto(ReviewPhoto? photo)
    {
        SelectedPhoto = photo;
        selectionChanged(photo);
    }

    public void RenderViewState()
    {
        RefreshAvailableTagOptions();
        RenderActiveTags();
        RenderLoadedPageState();
    }

    public void RenderLoadedPageState()
    {
        PhotoItems.Clear();
        selectionChanged(SelectedPhoto);

        foreach (var photo in CurrentPhotos)
        {
            PhotoItems.Add(new PhotoCardItem(photo, new AsyncRelayCommand(async _ =>
            {
                SelectPhoto(photo);
                await editAsync(photo);
            })));
        }

        OnPropertyChanged(nameof(PhotoItems));
    }

    private void RefreshAvailableTagOptions()
    {
        AvailableTagOptions.Clear();
        foreach (var tag in GetAvailableTagOptions())
        {
            AvailableTagOptions.Add(new TagPickerItem(tag));
        }

        OnPropertyChanged(nameof(AvailableTagOptions));
    }

    private void RenderActiveTags()
    {
        SelectedTagItems.Clear();
        foreach (var tag in SelectedTags.ToArray())
        {
            SelectedTagItems.Add(new TagChipItem(tag, new RelayCommand(_ =>
            {
                RemoveSelectedTag(tag.Id);
                RenderActiveTags();
                RefreshAvailableTagOptions();
            })));
        }

        OnPropertyChanged(nameof(SelectedTagItems));
    }

    private async Task LoadSuggestionsAsync()
    {
        AvailableYears = await repository.GetAvailableYearsAsync();
        AvailableDecades = await repository.GetAvailableDecadesAsync();
        OnPropertyChanged(nameof(AvailableYears));
        OnPropertyChanged(nameof(AvailableDecades));
    }

    private async Task LoadTagFilterAsync()
    {
        var selectedIds = selectedTags.Select(tag => tag.Id).ToHashSet();
        var tags = await repository.GetTagOptionsAsync();
        tagOptions = tags;
        selectedTags.RemoveAll(tag => !tags.Any(option => option.Id == tag.Id));
        foreach (var tag in tags.Where(tag => selectedIds.Contains(tag.Id) && selectedTags.All(selected => selected.Id != tag.Id)))
        {
            selectedTags.Add(tag);
        }
    }

    private async Task LoadPhotoPageAsync(HomeFilterState filter)
    {
        var page = await repository.GetPhotoPageAsync(BuildFilter(filter), PageNumber, pageSize);
        if (page.PageNumber > page.TotalPages)
        {
            PageNumber = page.TotalPages;
            page = await repository.GetPhotoPageAsync(BuildFilter(filter), PageNumber, pageSize);
        }

        CurrentPhotos = page.Photos;
        if (SelectedPhoto is not null && CurrentPhotos.All(photo => photo.Id != SelectedPhoto.Id))
        {
            SelectedPhoto = null;
        }

        PageText = BuildPageText(page);
    }

    private HomeFilterState BuildFilterState()
    {
        return new HomeFilterState(
            SearchText: SearchText,
            Year: Year,
            Decade: Decade,
            Status: SelectedStatusOption is ArchiveFileStatus selectedStatus ? selectedStatus : null,
            NoTagsOnly: NoTagsOnly,
            DuplicatesOnly: DuplicatesOnly,
            IncludeDuplicates: IncludeDuplicates,
            IncludeUnsupported: IncludeUnsupported,
            IncludeDeleted: IncludeDeleted,
            UncertainOrUnprocessedOnly: UncertainOrUnprocessedOnly,
            MediaType: ResolveMediaTypeFilter(),
            SortMode: ResolveSortMode());
    }

    private ReviewFilter BuildFilter(HomeFilterState state)
    {
        var (from, to) = ResolveDateFilter(state.Year, state.Decade);
        return new ReviewFilter(
            SearchText: state.SearchText,
            Status: state.Status,
            TagIds: selectedTags.Select(tag => tag.Id).ToArray(),
            NoTagsOnly: state.NoTagsOnly,
            DuplicatesOnly: state.DuplicatesOnly,
            IncludeDuplicates: state.IncludeDuplicates,
            IncludeUnsupported: state.IncludeUnsupported,
            IncludeDeleted: state.IncludeDeleted,
            UncertainOrUnprocessedOnly: state.UncertainOrUnprocessedOnly,
            From: from,
            To: to,
            MediaType: state.MediaType,
            SortMode: state.SortMode);
    }

    private ReviewMediaTypeFilter ResolveMediaTypeFilter()
    {
        return SelectedMediaTypeOption switch
        {
            "Images" => ReviewMediaTypeFilter.Images,
            "Videos" => ReviewMediaTypeFilter.Videos,
            _ => ReviewMediaTypeFilter.All
        };
    }

    private ReviewSortMode ResolveSortMode()
    {
        return SelectedSortModeOption is ReviewSortMode sortMode
            ? sortMode
            : ReviewSortMode.DateAscending;
    }

    private static (DateTimeOffset? From, DateTimeOffset? To) ResolveDateFilter(string? yearText, string? decadeText)
    {
        if (int.TryParse(yearText, out var year) && year is >= 1 and <= 9999)
        {
            var from = new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero);
            return (from, from.AddYears(1).AddTicks(-1));
        }

        if (int.TryParse(decadeText, out var decadeStart) && decadeStart is >= 1 and <= 9990)
        {
            var normalizedStart = decadeStart / 10 * 10;
            var from = new DateTimeOffset(normalizedStart, 1, 1, 0, 0, 0, TimeSpan.Zero);
            return (from, from.AddYears(10).AddTicks(-1));
        }

        return (null, null);
    }

    private static string BuildPageText(ReviewPhotoPage page)
    {
        return $"Page {page.PageNumber} of {page.TotalPages} ({page.TotalCount} visible; "
            + $"{page.Summary.SupportedImages} supported, "
            + $"{page.Summary.DuplicateFiles} duplicates hidden by default, "
            + $"{page.Summary.UnsupportedFiles} unsupported hidden by default, "
            + $"{page.Summary.DeletedFiles} hidden/deleted)";
    }
}

public sealed record PhotoCardItem(ReviewPhoto Photo, ICommand OpenCommand);

public sealed record TagPickerItem(TagOption Tag)
{
    public string DisplayName => Tag.DisplayName;
}

public sealed record TagChipItem(TagOption Tag, ICommand RemoveCommand)
{
    public string DisplayName => Tag.DisplayName;
}

public sealed record HomeFilterState(
    string? SearchText,
    string? Year,
    string? Decade,
    ArchiveFileStatus? Status,
    bool NoTagsOnly,
    bool DuplicatesOnly,
    bool IncludeDuplicates,
    bool IncludeUnsupported,
    bool IncludeDeleted,
    bool UncertainOrUnprocessedOnly,
    ReviewMediaTypeFilter MediaType,
    ReviewSortMode SortMode);
