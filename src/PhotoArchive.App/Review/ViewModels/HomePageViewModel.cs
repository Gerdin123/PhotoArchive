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
    private string selectedMediaTypeOption = "All";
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
        int pageSize = DefaultPageSize,
        ApplicationSettingsViewModel? appearance = null)
    {
        this.repository = repository;
        this.selectionChanged = selectionChanged ?? (_ => { });
        this.editAsync = editAsync ?? (_ => Task.CompletedTask);
        this.pageSize = pageSize;
        Appearance = appearance ?? new ApplicationSettingsViewModel(DirectorySetupSettingsStore.Default);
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
    public IReadOnlyList<string> MediaTypeOptions { get; } = ["All", "Images only", "Videos only"];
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
    public ApplicationSettingsViewModel Appearance { get; }

    public string ArchiveRootText => Path.GetDirectoryName(repository.DatabasePath) ?? repository.DatabasePath;
    public string ArchiveName => new DirectoryInfo(ArchiveRootText).Name;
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
    public string FilterPanelTitle => IsCompact ? $"Filter ({ActiveFilterItems.Count})" : "Search and filters";
    private bool isCompact;
    private bool compactFiltersExpanded;
    public bool IsCompact
    {
        get => isCompact;
        set
        {
            if (SetProperty(ref isCompact, value)) NotifyFilterPanel();
        }
    }

    public bool IsFilterPanelExpanded
    {
        get => IsCompact ? compactFiltersExpanded : Appearance.IsFilterPanelExpanded;
        set
        {
            if (value == IsFilterPanelExpanded) return;
            if (IsCompact) compactFiltersExpanded = value;
            else Appearance.IsFilterPanelExpanded = value;
            NotifyFilterPanel();
        }
    }

    public bool ShowCollapsedFilterSummary => !IsCompact && !IsFilterPanelExpanded;

    internal void NotifyFilterPanel()
    {
        OnPropertyChanged(nameof(IsFilterPanelExpanded));
        OnPropertyChanged(nameof(ShowCollapsedFilterSummary));
        OnPropertyChanged(nameof(FilterPanelTitle));
    }

    public string AdvancedFiltersButtonText => AreAdvancedFiltersVisible ? "Hide advanced filters" : "Advanced filters";

    public bool AreAdvancedFiltersVisible
    {
        get => areAdvancedFiltersVisible;
        set
        {
            if (SetProperty(ref areAdvancedFiltersVisible, value))
            {
                OnPropertyChanged(nameof(AdvancedFiltersButtonText));
            }
        }
    }

    private int filterTab;
    private long revision;
    private bool ready;
    private string countdown = string.Empty;
    private HomeFilterState? lastValidSearch;
    private IReadOnlyList<Guid> lastValidSearchTags = [];

    public bool IsReviewTab => FilterTab == 1;
    public int FilterTab
    {
        get => filterTab;
        set
        {
            if (value is not (0 or 1) || !SetProperty(ref filterTab, value)) return;
            OnPropertyChanged(nameof(IsReviewTab));
            ScheduleFilters(immediate: true);
        }
    }

    public string Countdown
    {
        get => countdown;
        private set
        {
            if (SetProperty(ref countdown, value)) OnPropertyChanged(nameof(HasCountdown));
        }
    }
    public bool HasCountdown => Countdown.Length > 0;

    private void ChangeFilter<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name)) ScheduleFilters();
    }

    private void ScheduleFilters(bool immediate = false)
    {
        if (!ready) return;
        _ = UpdateFiltersAsync(++revision, immediate);
    }

    private async Task UpdateFiltersAsync(long version, bool immediate)
    {
        try
        {
            for (var seconds = immediate ? 0 : 3; seconds > 0; seconds--)
            {
                Countdown = $"Updating in {seconds} s…";
                await Task.Delay(1000);
                if (version != revision) return;
            }
            Countdown = string.Empty;
            var filter = BuildFilterState();
            if (TryResolveCalendarRange(filter, out _))
                await ApplyFiltersAsync(filter);
            else if (immediate && lastValidSearch is not null)
            {
                var error = DateRangeError;
                var isFromError = IsFromDateError;
                PageNumber = 1;
                if (await LoadPhotoPageAsync(lastValidSearch, lastValidSearchTags))
                {
                    RenderLoadedPageState();
                    SetDateError(error, isFromError);
                }
            }
        }
        catch (Exception ex)
        {
            Diagnostics.AppLog.Current.Error(nameof(HomePageViewModel), "Home filter update failed.", ex);
            Countdown = "Filter update failed";
        }
    }

    private bool thumbnailJpegsOnly;
    public bool ThumbnailJpegsOnly { get => thumbnailJpegsOnly; set => ChangeFilter(ref thumbnailJpegsOnly, value); }

    private bool needsReviewOnly;
    public bool NeedsReviewOnly { get => needsReviewOnly; set => ChangeFilter(ref needsReviewOnly, value); }

    private bool uncertainDateOnly;
    public bool UncertainDateOnly { get => uncertainDateOnly; set => ChangeFilter(ref uncertainDateOnly, value); }

    private bool missingMetadataOnly;
    public bool MissingMetadataOnly { get => missingMetadataOnly; set => ChangeFilter(ref missingMetadataOnly, value); }

    private bool unfinishedOnly;
    public bool UnfinishedOnly { get => unfinishedOnly; set => ChangeFilter(ref unfinishedOnly, value); }

    public string? SearchText
    {
        get => searchText;
        set => ChangeFilter(ref searchText, value);
    }

    public string? FromDateText { get => fromDateText; set => ChangeFilter(ref fromDateText, value); }
    public string? ThroughDateText { get => throughDateText; set => ChangeFilter(ref throughDateText, value); }
    public string DateRangeError
    {
        get => dateRangeError;
        private set => SetDateError(value, false);
    }
    public bool HasDateRangeError => DateRangeError.Length > 0;
    private bool IsFromDateError { get; set; }
    public string? FromDateError => IsFromDateError ? DateRangeError : null;
    public string? ThroughDateError => IsFromDateError ? null : DateRangeError;
    public bool HasFromDateError => HasDateRangeError && IsFromDateError;
    public bool HasThroughDateError => HasDateRangeError && !IsFromDateError;

    private void SetDateError(string message, bool from)
    {
        if (dateRangeError == message && IsFromDateError == from) return;
        dateRangeError = message;
        IsFromDateError = from;
        OnPropertyChanged(nameof(DateRangeError));
        OnPropertyChanged(nameof(HasDateRangeError));
        OnPropertyChanged(nameof(FromDateError));
        OnPropertyChanged(nameof(ThroughDateError));
        OnPropertyChanged(nameof(HasFromDateError));
        OnPropertyChanged(nameof(HasThroughDateError));
    }

    public string? Year
    {
        get => year;
        set => ChangeFilter(ref year, value);
    }

    public string? Decade
    {
        get => decade;
        set => ChangeFilter(ref decade, value);
    }

    public object? SelectedStatusOption
    {
        get => selectedStatusOption;
        set => ChangeFilter(ref selectedStatusOption, value);
    }

    public bool NoTagsOnly
    {
        get => noTagsOnly;
        set => ChangeFilter(ref noTagsOnly, value);
    }

    public bool DuplicatesOnly
    {
        get => duplicatesOnly;
        set => ChangeFilter(ref duplicatesOnly, value);
    }

    public bool IncludeDuplicates
    {
        get => includeDuplicates;
        set => ChangeFilter(ref includeDuplicates, value);
    }

    public bool IncludeUnsupported
    {
        get => includeUnsupported;
        set => ChangeFilter(ref includeUnsupported, value);
    }

    public bool IncludeDeleted
    {
        get => includeDeleted;
        set => ChangeFilter(ref includeDeleted, value);
    }

    public bool UncertainOrUnprocessedOnly
    {
        get => uncertainOrUnprocessedOnly;
        set => ChangeFilter(ref uncertainOrUnprocessedOnly, value);
    }

    public string SelectedMediaTypeOption
    {
        get => selectedMediaTypeOption;
        set => ChangeFilter(ref selectedMediaTypeOption, value);
    }

    public object? SelectedSortModeOption
    {
        get => selectedSortModeOption;
        set => ChangeFilter(ref selectedSortModeOption, value);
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
        ready = true;
    }

    public async Task RefreshAsync()
    {
        await RefreshAsync(BuildFilterState());
    }

    public async Task RefreshAsync(HomeFilterState filter)
    {
        if (!TryResolveCalendarRange(filter, out _)) return;
        var version = ++revision;
        await LoadSuggestionsAsync();
        await LoadTagFilterAsync();
        if (version != revision) return;
        if (await LoadPhotoPageAsync(filter)) RenderViewState();
    }

    public async Task ApplyFiltersAsync()
    {
        await ApplyFiltersAsync(BuildFilterState());
    }

    public async Task ApplyFiltersAsync(HomeFilterState filter)
    {
        ++revision;
        Countdown = string.Empty;
        if (!TryResolveCalendarRange(filter, out _)) return;
        PageNumber = 1;
        if (await LoadPhotoPageAsync(filter)) RenderLoadedPageState();
    }

    public async Task PreviousPageAsync()
    {
        await PreviousPageAsync(BuildFilterState());
    }

    public async Task PreviousPageAsync(HomeFilterState filter)
    {
        if (!TryResolveCalendarRange(filter, out _)) return;
        PageNumber = Math.Max(1, PageNumber - 1);
        if (await LoadPhotoPageAsync(filter)) RenderLoadedPageState();
    }

    public async Task NextPageAsync()
    {
        await NextPageAsync(BuildFilterState());
    }

    public async Task NextPageAsync(HomeFilterState filter)
    {
        if (!TryResolveCalendarRange(filter, out _)) return;
        PageNumber++;
        if (await LoadPhotoPageAsync(filter)) RenderLoadedPageState();
    }

    public async Task FirstPageAsync()
    {
        if (!TryResolveCalendarRange(BuildFilterState(), out _)) return;
        PageNumber = 1;
        if (await LoadPhotoPageAsync(BuildFilterState())) RenderLoadedPageState();
    }

    public async Task LastPageAsync()
    {
        if (!TryResolveCalendarRange(BuildFilterState(), out _)) return;
        PageNumber = TotalPages;
        if (await LoadPhotoPageAsync(BuildFilterState())) RenderLoadedPageState();
    }

    public async Task ResetFiltersAsync()
    {
        ++revision;
        Countdown = string.Empty;
        ready = false;
        if (!IsReviewTab)
        {
            selectedTags.Clear();
            SelectedMediaTypeOption = MediaTypeOptions[0];
            SelectedSortModeOption = SortOptions[0];
            SearchText = null;
            Year = null;
            Decade = null;
            FromDateText = null;
            ThroughDateText = null;
            DateRangeError = string.Empty;
        }
        else
        {
            ThumbnailJpegsOnly = false;
            NeedsReviewOnly = UncertainDateOnly = MissingMetadataOnly = UnfinishedOnly = false;
            SelectedStatusOption = "Any status";
            NoTagsOnly = false;
            DuplicatesOnly = false;
            IncludeDuplicates = false;
            IncludeUnsupported = false;
            IncludeDeleted = false;
            UncertainOrUnprocessedOnly = false;
        }
        ready = true;
        RenderActiveTags();
        await ApplyFiltersAsync();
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
        ScheduleFilters();
        return true;
    }

    public bool RemoveSelectedTag(Guid tagId)
    {
        var removed = selectedTags.RemoveAll(tag => tag.Id == tagId) > 0;
        if (removed) ScheduleFilters();
        return removed;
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
        if (!IsReviewTab)
        {
            AddBoolFilterChip(SelectedMediaTypeOption, ResolveMediaTypeFilter() != ReviewMediaTypeFilter.All, () => SelectedMediaTypeOption = MediaTypeOptions[0]);
            AddTextFilterChip("Search", SearchText, () => SearchText = null);
            AddTextFilterChip("Year", Year, () => Year = null);
            AddTextFilterChip("Decade", Decade, () => Decade = null);
            AddTextFilterChip("From date", FromDateText, () => FromDateText = null);
            AddTextFilterChip("Through date", ThroughDateText, () => ThroughDateText = null);
            foreach (var tag in selectedTags.ToArray())
            {
                ActiveFilterItems.Add(new ActiveFilterChipItem(tag.DisplayName, new RelayCommand(_ =>
                {
                    RemoveSelectedTag(tag.Id);
                    RenderActiveTags();
                    RefreshAvailableTagOptions();

                })));
            }

        }
        else
        {
            if (SelectedStatusOption is ArchiveFileStatus status)
            {
                ActiveFilterItems.Add(new ActiveFilterChipItem($"Status: {status}", new RelayCommand(_ =>
                {
                    SelectedStatusOption = "Any status";

                })));
            }

            AddBoolFilterChip("No tags", NoTagsOnly, () => NoTagsOnly = false);
            AddBoolFilterChip("Duplicate only", DuplicatesOnly, () => DuplicatesOnly = false);
            AddBoolFilterChip("Include duplicates", IncludeDuplicates, () => IncludeDuplicates = false);
            AddBoolFilterChip("Include unsupported", IncludeUnsupported, () => IncludeUnsupported = false);
            AddBoolFilterChip("Include deleted", IncludeDeleted, () => IncludeDeleted = false);
            AddBoolFilterChip("Uncertain dates", UncertainOrUnprocessedOnly, () => UncertainOrUnprocessedOnly = false);
            AddBoolFilterChip("Thumbnail files (thm.jpg)", ThumbnailJpegsOnly, () => ThumbnailJpegsOnly = false);
            AddBoolFilterChip("Needs review", NeedsReviewOnly, () => NeedsReviewOnly = false);
            AddBoolFilterChip("Uncertain date", UncertainDateOnly, () => UncertainDateOnly = false);
            AddBoolFilterChip("Missing metadata", MissingMetadataOnly, () => MissingMetadataOnly = false);
            AddBoolFilterChip("Processing incomplete", UnfinishedOnly, () => UnfinishedOnly = false);
        }
        OnPropertyChanged(nameof(ActiveFilterItems));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(FilterPanelTitle));
    }

    private void AddTextFilterChip(string label, string? value, Action clear)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        ActiveFilterItems.Add(new ActiveFilterChipItem($"{label}: {value.Trim()}", new RelayCommand(_ =>
        {
            clear();

        })));
    }

    private void AddBoolFilterChip(string label, bool enabled, Action clear)
    {
        if (!enabled)
        {
            return;
        }

        ActiveFilterItems.Add(new ActiveFilterChipItem(label, new RelayCommand(_ =>
        {
            clear();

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

    private async Task<bool> LoadPhotoPageAsync(HomeFilterState filter, IReadOnlyList<Guid>? tagIds = null)
    {
        var version = ++revision;
        Countdown = string.Empty;
        var query = BuildFilter(filter);
        if (tagIds is not null) query = query with { TagIds = tagIds };
        var page = await repository.GetPhotoPageAsync(query, PageNumber, pageSize);
        if (version != revision) return false;
        if (page.PageNumber > page.TotalPages)
        {
            PageNumber = page.TotalPages;
            page = await repository.GetPhotoPageAsync(query, PageNumber, pageSize);
        }

        if (version != revision) return false;
        if (!IsReviewTab)
        {
            lastValidSearch = filter;
            lastValidSearchTags = query.TagIds ?? [];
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
        return true;
    }

    private HomeFilterState BuildFilterState()
    {
        return new HomeFilterState(
            SearchText: IsReviewTab ? null : SearchText,
            Year: IsReviewTab ? null : Year,
            Decade: IsReviewTab ? null : Decade,
            Status: IsReviewTab && SelectedStatusOption is ArchiveFileStatus selectedStatus ? selectedStatus : null,
            NoTagsOnly: IsReviewTab && NoTagsOnly,
            DuplicatesOnly: IsReviewTab && DuplicatesOnly,
            IncludeDuplicates: IsReviewTab && IncludeDuplicates,
            IncludeUnsupported: IsReviewTab && IncludeUnsupported,
            IncludeDeleted: IsReviewTab && IncludeDeleted,
            UncertainOrUnprocessedOnly: IsReviewTab && UncertainOrUnprocessedOnly,
            MediaType: IsReviewTab ? ReviewMediaTypeFilter.All : ResolveMediaTypeFilter(),
            SortMode: IsReviewTab ? ReviewSortMode.DateAscending : ResolveSortMode(),
            FromDate: IsReviewTab ? null : FromDateText,
            ThroughDate: IsReviewTab ? null : ThroughDateText);
    }

    private ReviewFilter BuildFilter(HomeFilterState state)
    {
        TryResolveCalendarRange(state, out var range);
        return new ReviewFilter(
            SearchText: state.SearchText,
            Status: state.Status,
            TagIds: IsReviewTab ? [] : selectedTags.Select(tag => tag.Id).ToArray(),
            NoTagsOnly: state.NoTagsOnly,
            DuplicatesOnly: state.DuplicatesOnly,
            IncludeDuplicates: state.IncludeDuplicates,
            IncludeUnsupported: state.IncludeUnsupported,
            IncludeDeleted: state.IncludeDeleted,
            UncertainOrUnprocessedOnly: state.UncertainOrUnprocessedOnly,
            NeedsReviewOnly: IsReviewTab && NeedsReviewOnly,
            ThumbnailJpegsOnly: IsReviewTab && ThumbnailJpegsOnly,
            UncertainDateOnly: IsReviewTab && UncertainDateOnly,
            MissingMetadataOnly: IsReviewTab && MissingMetadataOnly,
            UnfinishedOnly: IsReviewTab && UnfinishedOnly,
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
            {
                var formatted = System.Text.RegularExpressions.Regex.IsMatch(text.Trim(), @"^[0-9]{4}-[0-9]{2}-[0-9]{2}$");
                SetDateError(formatted ? "Enter a valid calendar date." : "Enter dates as yyyy-MM-dd.", start);
                return false;
            }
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

public sealed record ActiveFilterChipItem(string Label, ICommand RemoveCommand)
{
    public string RemoveLabel => $"Remove filter {Label}";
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
    ReviewSortMode SortMode,
    string? FromDate = null,
    string? ThroughDate = null);
