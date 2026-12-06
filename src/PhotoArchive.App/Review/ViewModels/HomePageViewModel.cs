using PhotoArchive.Core.Domain;
using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Globalization;

namespace PhotoArchive.App.Review;

public sealed class HomePageViewModel : ObservableViewModel
{
    private const int DefaultPageSize = 24;
    private static readonly IReadOnlyList<SortPickerItem> DefaultSortOptions =
    [
        new(ReviewSortMode.DateAscending, "Date ascending"),
        new(ReviewSortMode.DateDescending, "Date descending"),
        new(ReviewSortMode.FileName, "Name"),
        new(ReviewSortMode.Status, "Review status"),
        new(ReviewSortMode.DateConfidence, "Date confidence")
    ];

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
    private string? fromDateText;
    private string? throughDateText;
    private string dateRangeError = string.Empty;
    private object? selectedStatusOption = "Any status";
    private bool noTagsOnly;
    private bool duplicatesOnly;
    private bool includeDuplicates;
    private bool includeUnsupported;
    private bool includeDeleted;
    private bool uncertainOrUnprocessedOnly;
    private string selectedMediaTypeOption = "All supported media";
    private object? selectedSortModeOption = DefaultSortOptions[0];
    private string pageText = string.Empty;
    private string pageTitle = "Page 1 of 1";
    private string pageSummaryText = "0 visible on this page - 0 matching files - sorted by date ascending";
    private string pagerSummaryText = "Showing 0-0 of 0 matching files. Archive totals include hidden categories only when their filters are enabled.";
    private string visibleCountText = "0";
    private string imageCountText = "0";
    private string videoCountText = "0";
    private string duplicateCountText = "0";
    private string unsupportedCountText = "0";
    private string deletedCountText = "0";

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
        FirstPageCommand = new AsyncRelayCommand(_ => FirstPageAsync());
        LastPageCommand = new AsyncRelayCommand(_ => LastPageAsync());
        EditSelectedCommand = new AsyncRelayCommand(_ => this.editAsync(SelectedPhoto));
        ToggleAdvancedFiltersCommand = new RelayCommand(_ => AreAdvancedFiltersVisible = !AreAdvancedFiltersVisible);
        ResetFiltersCommand = new AsyncRelayCommand(_ => ResetFiltersAsync());
    }

    public ObservableCollection<PhotoCardItem> PhotoItems { get; } = [];
    public ObservableCollection<TagPickerItem> AvailableTagOptions { get; } = [];
    public ObservableCollection<TagChipItem> SelectedTagItems { get; } = [];
    public ObservableCollection<ActiveFilterChipItem> ActiveFilterItems { get; } = [];
    public IReadOnlyList<object> StatusOptions { get; } =
        new object[] { "Any status" }.Concat(Enum.GetValues<ArchiveFileStatus>().Cast<object>()).ToArray();
    public IReadOnlyList<SortPickerItem> SortOptions { get; } = DefaultSortOptions;
    public IReadOnlyList<string> MediaTypeOptions { get; } = ["All supported media", "Images only", "Videos only"];
    public int PageNumber { get; private set; } = 1;
    public int TotalPages { get; private set; } = 1;
    public IReadOnlyList<TagOption> TagOptions => tagOptions;
    public IReadOnlyList<TagOption> SelectedTags => selectedTags;
    public IReadOnlyList<int> AvailableYears { get; private set; } = [];
    public IReadOnlyList<int> AvailableDecades { get; private set; } = [];
    public ICommand ApplyFiltersCommand { get; }
    public ICommand PreviousPageCommand { get; }
    public ICommand NextPageCommand { get; }
    public ICommand FirstPageCommand { get; }
    public ICommand LastPageCommand { get; }
    public ICommand EditSelectedCommand { get; }
    public ICommand ToggleAdvancedFiltersCommand { get; }
    public ICommand ResetFiltersCommand { get; }

    public string ArchiveRootText => Path.GetDirectoryName(repository.DatabasePath) ?? repository.DatabasePath;
    public string DatabasePathText => repository.DatabasePath;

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

    public string PageTitle
    {
        get => pageTitle;
        private set => SetProperty(ref pageTitle, value);
    }

    public string PageSummaryText
    {
        get => pageSummaryText;
        private set => SetProperty(ref pageSummaryText, value);
    }

    public string PagerSummaryText
    {
        get => pagerSummaryText;
        private set => SetProperty(ref pagerSummaryText, value);
    }

    public string VisibleCountText
    {
        get => visibleCountText;
        private set => SetProperty(ref visibleCountText, value);
    }

    public string ImageCountText
    {
        get => imageCountText;
        private set => SetProperty(ref imageCountText, value);
    }

    public string VideoCountText
    {
        get => videoCountText;
        private set => SetProperty(ref videoCountText, value);
    }

    public string DuplicateCountText
    {
        get => duplicateCountText;
        private set => SetProperty(ref duplicateCountText, value);
    }

    public string UnsupportedCountText
    {
        get => unsupportedCountText;
        private set => SetProperty(ref unsupportedCountText, value);
    }

    public string DeletedCountText
    {
        get => deletedCountText;
        private set => SetProperty(ref deletedCountText, value);
    }

    public bool HasActiveFilters => ActiveFilterItems.Count > 0;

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

    public string? FromDateText { get => fromDateText; set => SetProperty(ref fromDateText, value); }
    public string? ThroughDateText { get => throughDateText; set => SetProperty(ref throughDateText, value); }
    public string DateRangeError
    {
        get => dateRangeError;
        private set { if (SetProperty(ref dateRangeError, value)) OnPropertyChanged(nameof(HasDateRangeError)); }
    }
    public bool HasDateRangeError => DateRangeError.Length > 0;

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
            if (value is null)
            {
                selectedTagCandidate = null;
                OnPropertyChanged();
                return;
            }

            selectedTagCandidate = value;
            if (AddSelectedTag(value.Tag))
            {
                RenderActiveTags();
                RenderActiveFilters();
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
        if (!TryResolveCalendarRange(filter, out _)) return;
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
        if (!TryResolveCalendarRange(filter, out _)) return;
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
        if (!TryResolveCalendarRange(filter, out _)) return;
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
        if (!TryResolveCalendarRange(filter, out _)) return;
        PageNumber++;
        await LoadPhotoPageAsync(filter);
        RenderLoadedPageState();
    }

    public async Task FirstPageAsync()
    {
        if (!TryResolveCalendarRange(BuildFilterState(), out _)) return;
        PageNumber = 1;
        await LoadPhotoPageAsync(BuildFilterState());
        RenderLoadedPageState();
    }

    public async Task LastPageAsync()
    {
        if (!TryResolveCalendarRange(BuildFilterState(), out _)) return;
        PageNumber = TotalPages;
        await LoadPhotoPageAsync(BuildFilterState());
        RenderLoadedPageState();
    }

    public async Task ResetFiltersAsync()
    {
        SearchText = null;
        Year = null;
        Decade = null;
        FromDateText = null;
        ThroughDateText = null;
        DateRangeError = string.Empty;
        SelectedStatusOption = "Any status";
        NoTagsOnly = false;
        DuplicatesOnly = false;
        IncludeDuplicates = false;
        IncludeUnsupported = false;
        IncludeDeleted = false;
        UncertainOrUnprocessedOnly = false;
        SelectedMediaTypeOption = MediaTypeOptions[0];
        SelectedSortModeOption = SortOptions[0];
        selectedTags.Clear();
        PageNumber = 1;
        await RefreshAsync();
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
        selectionChanged(SelectedPhoto);
        for (var index = 0; index < CurrentPhotos.Count; index++)
        {
            var photo = CurrentPhotos[index];
            if (index < PhotoItems.Count) PhotoItems[index].Update(photo);
            else PhotoItems.Add(new PhotoCardItem(photo, async selected =>
            {
                SelectPhoto(selected);
                await editAsync(selected);
            }));
        }
        while (PhotoItems.Count > CurrentPhotos.Count) PhotoItems.RemoveAt(PhotoItems.Count - 1);

        OnPropertyChanged(nameof(PhotoItems));
        RenderActiveFilters();
    }

    private void RefreshAvailableTagOptions()
    {
        AvailableTagOptions.Clear();
        foreach (var tag in tagOptions)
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
                RenderActiveFilters();
            })));
        }

        OnPropertyChanged(nameof(SelectedTagItems));
    }

    private void RenderActiveFilters()
    {
        ActiveFilterItems.Clear();
        AddTextFilterChip("Search", SearchText, () => SearchText = null);
        AddTextFilterChip("Year", Year, () => Year = null);
        AddTextFilterChip("Decade", Decade, () => Decade = null);
        AddTextFilterChip("From date", FromDateText, () => FromDateText = null);
        AddTextFilterChip("Through date", ThroughDateText, () => ThroughDateText = null);
        foreach (var tag in selectedTags.ToArray())
        {
            ActiveFilterItems.Add(new ActiveFilterChipItem(tag.DisplayName, new AsyncRelayCommand(async _ =>
            {
                RemoveSelectedTag(tag.Id);
                RenderActiveTags();
                RefreshAvailableTagOptions();
                await ApplyFiltersAsync();
            })));
        }

        if (SelectedStatusOption is ArchiveFileStatus status)
        {
            ActiveFilterItems.Add(new ActiveFilterChipItem($"Status: {status}", new AsyncRelayCommand(async _ =>
            {
                SelectedStatusOption = "Any status";
                await ApplyFiltersAsync();
            })));
        }

        AddBoolFilterChip("No tags", NoTagsOnly, () => NoTagsOnly = false);
        AddBoolFilterChip("Duplicate only", DuplicatesOnly, () => DuplicatesOnly = false);
        AddBoolFilterChip("Include duplicates", IncludeDuplicates, () => IncludeDuplicates = false);
        AddBoolFilterChip("Include unsupported", IncludeUnsupported, () => IncludeUnsupported = false);
        AddBoolFilterChip("Include deleted", IncludeDeleted, () => IncludeDeleted = false);
        AddBoolFilterChip("Uncertain dates", UncertainOrUnprocessedOnly, () => UncertainOrUnprocessedOnly = false);
        OnPropertyChanged(nameof(ActiveFilterItems));
        OnPropertyChanged(nameof(HasActiveFilters));
    }

    private void AddTextFilterChip(string label, string? value, Action clear)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        ActiveFilterItems.Add(new ActiveFilterChipItem($"{label}: {value.Trim()}", new AsyncRelayCommand(async _ =>
        {
            clear();
            await ApplyFiltersAsync();
        })));
    }

    private void AddBoolFilterChip(string label, bool enabled, Action clear)
    {
        if (!enabled)
        {
            return;
        }

        ActiveFilterItems.Add(new ActiveFilterChipItem(label, new AsyncRelayCommand(async _ =>
        {
            clear();
            await ApplyFiltersAsync();
        })));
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
        selectedTags.Clear();
        selectedTags.AddRange(tags.Where(tag => selectedIds.Contains(tag.Id)));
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
        TotalPages = page.TotalPages;
        if (SelectedPhoto is not null && CurrentPhotos.All(photo => photo.Id != SelectedPhoto.Id))
        {
            SelectedPhoto = null;
        }

        PageText = BuildPageText(page);
        PageTitle = $"Page {page.PageNumber} of {page.TotalPages}";
        PageSummaryText = $"{page.Photos.Count} visible on this page - {page.TotalCount} matching files - sorted by {FormatSortMode(BuildFilterState().SortMode)}";
        var start = page.TotalCount == 0 ? 0 : ((page.PageNumber - 1) * page.PageSize) + 1;
        var end = page.TotalCount == 0 ? 0 : Math.Min(page.TotalCount, start + page.Photos.Count - 1);
        PagerSummaryText = $"Showing {start}-{end} of {page.TotalCount} matching files. Archive totals include hidden categories only when their filters are enabled.";
        VisibleCountText = page.TotalCount.ToString();
        ImageCountText = page.Summary.SupportedImages.ToString();
        VideoCountText = page.Summary.SupportedVideos.ToString();
        DuplicateCountText = page.Summary.DuplicateFiles.ToString();
        UnsupportedCountText = page.Summary.UnsupportedFiles.ToString();
        DeletedCountText = page.Summary.DeletedFiles.ToString();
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
            SortMode: ResolveSortMode(),
            FromDate: FromDateText,
            ThroughDate: ThroughDateText);
    }

    private ReviewFilter BuildFilter(HomeFilterState state)
    {
        TryResolveCalendarRange(state, out var range);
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
            CalendarFrom: range.From,
            CalendarThrough: range.Through,
            MediaType: state.MediaType,
            SortMode: state.SortMode);
    }

    private ReviewMediaTypeFilter ResolveMediaTypeFilter()
    {
        return SelectedMediaTypeOption switch
        {
            "Images" or "Images only" => ReviewMediaTypeFilter.Images,
            "Videos" or "Videos only" => ReviewMediaTypeFilter.Videos,
            _ => ReviewMediaTypeFilter.All
        };
    }

    private ReviewSortMode ResolveSortMode()
    {
        return SelectedSortModeOption switch
        {
            SortPickerItem item => item.Mode,
            ReviewSortMode sortMode => sortMode,
            _ => ReviewSortMode.DateAscending
        };
    }

    private bool TryResolveCalendarRange(HomeFilterState state, out CalendarDateRange range)
    {
        range = new();
        DateOnly? from = null, through = null;
        foreach (var (text, start) in new[] { (state.FromDate, true), (state.ThroughDate, false) })
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (!DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            { DateRangeError = "Enter dates as yyyy-MM-dd."; return false; }
            if (start) from = date; else through = date;
        }
        if (from is not null && through is not null && from > through)
        { DateRangeError = "The start date must be on or before the end date."; return false; }
        DateRangeError = string.Empty;
        range = new CalendarDateRange(from, through).Intersect(CalendarDateRange.ForPeriod(
            int.TryParse(state.Year, out var year) ? year : null, int.TryParse(state.Decade, out var decade) ? decade : null));
        return true;
    }

    private static string BuildPageText(ReviewPhotoPage page)
    {
        return $"Page {page.PageNumber} of {page.TotalPages} ({page.TotalCount} visible; "
            + $"{page.Summary.SupportedMedia} supported, "
            + $"{page.Summary.DuplicateFiles} duplicates hidden by default, "
            + $"{page.Summary.UnsupportedFiles} unsupported hidden by default, "
            + $"{page.Summary.DeletedFiles} hidden/deleted)";
    }

    private static string FormatSortMode(ReviewSortMode sortMode)
    {
        return sortMode switch
        {
            ReviewSortMode.DateDescending => "date descending",
            ReviewSortMode.FileName => "name",
            ReviewSortMode.Status => "review status",
            ReviewSortMode.DateConfidence => "date confidence",
            _ => "date ascending"
        };
    }
}

public sealed class PhotoCardItem : ObservableViewModel
{
    private ReviewPhoto photo;
    public PhotoCardItem(ReviewPhoto photo, Func<ReviewPhoto, Task> open)
    {
        this.photo = photo;
        OpenCommand = new AsyncRelayCommand(_ => open(Photo));
    }
    public ReviewPhoto Photo { get => photo; private set => SetProperty(ref photo, value); }
    public ICommand OpenCommand { get; }
    public void Update(ReviewPhoto value) => Photo = value;
}

public sealed record TagPickerItem(TagOption Tag)
{
    public string DisplayName => Tag.DisplayName;
}

public sealed record SortPickerItem(ReviewSortMode Mode, string Label)
{
    public override string ToString()
    {
        return Label;
    }
}

public sealed record TagChipItem(TagOption Tag, ICommand RemoveCommand)
{
    public string DisplayName => Tag.DisplayName;
}

public sealed record ActiveFilterChipItem(string Label, ICommand RemoveCommand);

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
    ReviewSortMode SortMode,
    string? FromDate = null,
    string? ThroughDate = null);
