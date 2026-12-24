using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using NigerianNewGrid.Constants;
using NigerianNewGrid.Services;
using NigerianNewsGrid.Client;
using NigerianNewsGrid.Client.Helpers;
using NigerianNewsGrid.Client.Models;
using System.Collections.ObjectModel;
using System.Text.Json;

namespace NigerianNewGrid.ViewModels;

/// <summary>
/// ViewModel for the Discover tab (search, category filter, trending videos, keyword alerts, and pagination).
/// Extracted from DiscoverPage.xaml.cs to satisfy clean MVVM separation and SRP (Fix #13 / Fix #33).
/// </summary>
public partial class DiscoverViewModel : ObservableObject, IDisposable, IQueryAttributable
{
    private readonly NewsApiClient _apiClient;
    private readonly IKeywordMatchingService _keywordMatchingService;
    private readonly IRecentlyReadService _recentlyReadService;
    private readonly IBookmarkService _bookmarkService;
    private readonly IStoryRepository _storyRepository;
    private readonly IUserPreferencesService _userPreferences;
    private readonly IArticleInteractionService _interactionService;
    private readonly ILogger<DiscoverViewModel> _logger;

    private CancellationTokenSource? _searchCts;

    private static JsonSerializerOptions JsonOptions => SharedJsonOptions.Default;

    private List<BriefingItem> _allItems = [];
    private List<BriefingItem> _categoryArticles = [];
    private List<BriefingItem> _arrangedCategoryFeed = [];
    private List<BriefingItem> _searchResults = [];
    private List<BriefingItem> _inFeedSponsors = [];
    private DateTime _sponsorsLoadedUtc = DateTime.MinValue;
    private readonly HashSet<string> _trackedSponsorImpressions = new(StringComparer.OrdinalIgnoreCase);
    private List<VideoStoryItem> _trendingVideos = [];

    private int _searchPage = 1;
    private int _categoryPage = 1;
    private bool _hasMoreCategoryPages = true;
    private const int CategoryBatchSize = 15;
    private int _displayedCategoryCount = CategoryBatchSize;

    // ── Observable Properties ─────────────────────────────────────
    [ObservableProperty] public partial ObservableCollection<BriefingItem> FilteredItems { get; set; } = [];
    [ObservableProperty] public partial ObservableCollection<VideoStoryItem> TrendingVideos { get; set; } = [];
    [ObservableProperty] public partial ObservableCollection<TrendingStoryItem> TrendingStories { get; set; } = [];
    [ObservableProperty] public partial bool HasTrendingStories { get; set; } = false;
    [ObservableProperty] public partial bool IsTrendingStoriesVisible { get; set; } = false;
    [ObservableProperty] public partial string SelectedCategory { get; set; } = "All";
    [ObservableProperty] public partial string SearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial string ResultsHeader { get; set; } = "Recent News Articles";
    [ObservableProperty] public partial bool IsResultsHeaderVisible { get; set; } = true;
    [ObservableProperty] public partial bool IsEmptyStateVisible { get; set; } = false;
    [ObservableProperty] public partial bool IsLoadMoreVisible { get; set; } = false;
    [ObservableProperty] public partial string LoadMoreText { get; set; } = "Load More Stories...";
    [ObservableProperty] public partial bool IsTrendingSectionVisible { get; set; } = true;
    [ObservableProperty] public partial bool IsClearButtonVisible { get; set; } = false;
    [ObservableProperty] public partial bool IsSearchMode { get; set; } = false;
    [ObservableProperty] public partial bool IsLoading { get; set; } = false;
    [ObservableProperty] public partial bool IsLoadingMore { get; set; } = false;

    public DiscoverViewModel(
        NewsApiClient apiClient,
        IKeywordMatchingService keywordMatchingService,
        IRecentlyReadService recentlyReadService,
        IBookmarkService bookmarkService,
        IStoryRepository storyRepository,
        IUserPreferencesService userPreferences,
        IArticleInteractionService interactionService,
        ILogger<DiscoverViewModel> logger)
    {
        _apiClient = apiClient;
        _keywordMatchingService = keywordMatchingService;
        _recentlyReadService = recentlyReadService;
        _bookmarkService = bookmarkService;
        _storyRepository = storyRepository;
        _userPreferences = userPreferences;
        _interactionService = interactionService;
        _logger = logger;
    }

    // ── Commands ──────────────────────────────────────────────────

    [RelayCommand]
    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            await LoadFromCacheAsync();

            var filterTask = (!IsSearchMode && string.IsNullOrWhiteSpace(SearchQuery))
                ? ApplyCategoryFilterAsync(SelectedCategory)
                : (!string.IsNullOrWhiteSpace(SearchQuery) ? SearchAsync(SearchQuery) : Task.CompletedTask);

            await Task.WhenAll(
                filterTask,
                LoadTrendingVideosAsync(),
                LoadTrendingStoriesAsync());
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task ApplyCategoryFilterAsync(string? category)
    {
        category ??= "All";
        SelectedCategory = category;
        IsSearchMode = false;
        _categoryPage = 1;
        _hasMoreCategoryPages = true;
        _categoryArticles.Clear();
        _arrangedCategoryFeed.Clear();
        IsLoadMoreVisible = false;
        UpdateTrendingVisibility();

        if (string.Equals(category, "RecentlyRead", StringComparison.OrdinalIgnoreCase))
        {
            var readStories = _recentlyReadService.GetRecentlyRead().ToList();
            _arrangedCategoryFeed = readStories;
            UpdateFeedDisplay(_arrangedCategoryFeed, $"📖 Recently Read Stories ({readStories.Count})");
            return;
        }

        if (string.Equals(category, "KeywordAlerts", StringComparison.OrdinalIgnoreCase))
        {
            var keywords = _userPreferences.MonitoredKeywords;
            if (keywords.Count > 0)
            {
                var pool = _categoryArticles.Count > 0 ? _categoryArticles : _allItems;
                var matches = _keywordMatchingService.EvaluateFreshArticles(
                    pool,
                    keywords,
                    publishedAfterUtc: DateTime.MinValue);

                var list = SortStoriesByDateDescending(matches.Select(m => m.Article));
                var kwSummary = string.Join(", ", keywords);
                _arrangedCategoryFeed = list;
                UpdateFeedDisplay(list, $"🔔 Monitored Topic Alerts ({list.Count} stories matching: {kwSummary})");
            }
            else
            {
                _arrangedCategoryFeed = [];
                UpdateFeedDisplay([], "🔔 Monitored Keyword Topics (No active keywords)");
            }
            return;
        }

        if (string.Equals(category, "Opinion", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(category, "Opinions", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                EnsureApiBaseUrl();

                var articles = await _apiClient.GetOpinionsAsync(days: 14, page: 1, pageSize: 30);
                if (articles.Count > 0)
                {
                    _categoryArticles = SortStoriesByDateDescending(articles);
                    _hasMoreCategoryPages = articles.Count >= 30;
                }
                else
                {
                    _categoryArticles = SortStoriesByDateDescending(_allItems.Where(i =>
                        string.Equals(i.ContentType, "Opinion", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(i.Category, "Opinion", StringComparison.OrdinalIgnoreCase)));
                    _hasMoreCategoryPages = false;
                }
            }
            catch
            {
                _categoryArticles = SortStoriesByDateDescending(_allItems.Where(i =>
                    string.Equals(i.ContentType, "Opinion", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(i.Category, "Opinion", StringComparison.OrdinalIgnoreCase)));
                _hasMoreCategoryPages = false;
            }

            var isOnline = Connectivity.Current.NetworkAccess == NetworkAccess.Internet;
            var opinionSponsors = await GetEligibleInFeedSponsorsAsync("Opinion");
            _arrangedCategoryFeed = FeedSlotPlacementHelper.ArrangeFeed(_categoryArticles, opinionSponsors, includeAdMobPlaceholders: isOnline);
            UpdateFeedDisplay(_arrangedCategoryFeed, $"✍️ Editorials & Opinions — Major Outlets ({_categoryArticles.Count})");
            return;
        }

        try
        {
            EnsureApiBaseUrl();

            var catParam = string.Equals(category, "All", StringComparison.OrdinalIgnoreCase) ? null : category;
            var articles = await _apiClient.GetArticlesAsync(category: catParam, days: 7, page: 1, pageSize: 30);

            if (articles.Count > 0)
            {
                _categoryArticles = SortStoriesByDateDescending(articles);
                _hasMoreCategoryPages = articles.Count >= 30;
            }
            else
            {
                _categoryArticles = string.Equals(category, "All", StringComparison.OrdinalIgnoreCase)
                    ? SortStoriesByDateDescending(_allItems)
                    : SortStoriesByDateDescending(_allItems.Where(i => string.Equals(i.Category, category, StringComparison.OrdinalIgnoreCase)));
                _hasMoreCategoryPages = false;
            }
        }
        catch
        {
            _categoryArticles = string.Equals(category, "All", StringComparison.OrdinalIgnoreCase)
                ? SortStoriesByDateDescending(_allItems)
                : SortStoriesByDateDescending(_allItems.Where(i => string.Equals(i.Category, category, StringComparison.OrdinalIgnoreCase)));
            _hasMoreCategoryPages = false;
        }

        var headerTitle = string.Equals(category, "All", StringComparison.OrdinalIgnoreCase)
            ? $"All News Articles — Past 7 Days ({_categoryArticles.Count})"
            : $"{category} Articles — Past 7 Days ({_categoryArticles.Count})";

        var isConnected = Connectivity.Current.NetworkAccess == NetworkAccess.Internet;
        var eligibleSponsors = await GetEligibleInFeedSponsorsAsync(category);
        _arrangedCategoryFeed = FeedSlotPlacementHelper.ArrangeFeed(_categoryArticles, eligibleSponsors, includeAdMobPlaceholders: isConnected);
        UpdateFeedDisplay(_arrangedCategoryFeed, headerTitle);
    }

    [RelayCommand]
    public async Task SearchAsync(string? query)
    {
        query = query?.Trim() ?? string.Empty;
        SearchQuery = query;

        if (string.IsNullOrWhiteSpace(query))
        {
            IsClearButtonVisible = false;
            await ApplyCategoryFilterAsync(SelectedCategory);
            return;
        }

        IsSearchMode = true;
        IsClearButtonVisible = true;
        UpdateTrendingVisibility();
        _searchPage = 1;
        _searchResults.Clear();

        ResultsHeader = $"Searching \"{query}\"...";
        IsEmptyStateVisible = false;
        IsResultsHeaderVisible = true;

        await FetchSearchBatchAsync();
    }

    [RelayCommand]
    public async Task ClearSearchAsync()
    {
        SearchQuery = string.Empty;
        IsClearButtonVisible = false;
        IsSearchMode = false;
        await ApplyCategoryFilterAsync(SelectedCategory);
    }

    [RelayCommand]
    public async Task OpenTrendingStoryAsync(TrendingStoryItem? story)
    {
        if (story == null) return;

        if (Shell.Current is not null)
        {
            try
            {
                await Shell.Current.GoToAsync("storycluster", new Dictionary<string, object>
                {
                    ["Story"] = story
                });
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to navigate to storycluster from Discover; falling back to search.");
            }
        }

        var query = GetSearchQueryForStory(story);
        SearchQuery = query;
        await SearchAsync(query);
    }

    public static string GetSearchQueryForStory(TrendingStoryItem story)
    {
        if (story.Topics.Count > 0 && !string.IsNullOrWhiteSpace(story.Topics[0]))
        {
            return story.Topics[0];
        }

        var stopwords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "a", "an", "the", "and", "or", "in", "on", "at", "to", "for", "of", "with", "by", "from",
            "as", "is", "was", "are", "were", "been", "be", "has", "have", "had", "how", "what",
            "when", "where", "who", "which", "why", "this", "that", "these", "those", "it", "its",
            "says", "said", "over", "after", "into", "amid", "will", "new", "all", "out", "about",
            "breaking", "report", "reports", "nigeria", "nigerian"
        };

        var words = story.Title
            .Split(new[] { ' ', '-', '—', ':', ',', '.', ';', '?', '!', '"', '\'', '‘', '’' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 2 && !stopwords.Contains(w))
            .Take(3)
            .ToList();

        return words.Count > 0 ? string.Join(" ", words) : story.Title;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("query", out var queryObj) && queryObj is string qStr && !string.IsNullOrWhiteSpace(qStr))
        {
            var decoded = Uri.UnescapeDataString(qStr);
            SearchQuery = decoded;
            IsClearButtonVisible = true;
            _ = SearchAsync(decoded);
        }
    }

    [RelayCommand]
    public async Task LoadMoreAsync()
    {
        if (IsLoadingMore) return;
        IsLoadingMore = true;

        try
        {
            if (IsSearchMode)
            {
                _searchPage++;
                await FetchSearchBatchAsync();
                return;
            }

            // In-memory batching: append next batch
            if (_displayedCategoryCount < _arrangedCategoryFeed.Count)
            {
                var nextBatch = _arrangedCategoryFeed.Skip(_displayedCategoryCount).Take(CategoryBatchSize).ToList();
                _displayedCategoryCount += nextBatch.Count;
                foreach (var item in nextBatch)
                {
                    FilteredItems.Add(item);
                }

                IsLoadMoreVisible = _displayedCategoryCount < _arrangedCategoryFeed.Count || _hasMoreCategoryPages;
                LoadMoreText = "Load More Stories...";
                return;
            }

            // Fetch next page from API
            if (_hasMoreCategoryPages &&
                !string.Equals(SelectedCategory, "RecentlyRead", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(SelectedCategory, "KeywordAlerts", StringComparison.OrdinalIgnoreCase))
            {
                LoadMoreText = "Loading more stories...";
                _categoryPage++;

                EnsureApiBaseUrl();

                var catParam = string.Equals(SelectedCategory, "All", StringComparison.OrdinalIgnoreCase) ? null : SelectedCategory;
                List<BriefingItem> newArticles;

                if (string.Equals(SelectedCategory, "Opinion", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(SelectedCategory, "Opinions", StringComparison.OrdinalIgnoreCase))
                {
                    newArticles = await _apiClient.GetOpinionsAsync(days: 14, page: _categoryPage, pageSize: 30);
                }
                else
                {
                    newArticles = await _apiClient.GetArticlesAsync(category: catParam, days: 7, page: _categoryPage, pageSize: 30);
                }

                if (newArticles.Count > 0)
                {
                    if (newArticles.Count < 30)
                    {
                        _hasMoreCategoryPages = false;
                    }

                    var uniqueNew = SortStoriesByDateDescending(
                        newArticles.Where(a => !_categoryArticles.Any(existing => string.Equals(existing.Id, a.Id, StringComparison.OrdinalIgnoreCase))));
                    _categoryArticles.AddRange(uniqueNew);

                    var isOnline = Connectivity.Current.NetworkAccess == NetworkAccess.Internet;
                    var newArranged = FeedSlotPlacementHelper.ArrangeFeed(uniqueNew, [], includeAdMobPlaceholders: isOnline);
                    _arrangedCategoryFeed.AddRange(newArranged);

                    foreach (var item in newArranged)
                    {
                        FilteredItems.Add(item);
                    }

                    _displayedCategoryCount += newArranged.Count;
                    IsLoadMoreVisible = _hasMoreCategoryPages;
                    LoadMoreText = "Load More Stories...";

                    var catTitle = string.Equals(SelectedCategory, "All", StringComparison.OrdinalIgnoreCase)
                        ? "All News Articles"
                        : $"{SelectedCategory} Articles";
                    ResultsHeader = $"{catTitle} — Past 7 Days ({_categoryArticles.Count})";
                }
                else
                {
                    _hasMoreCategoryPages = false;
                    IsLoadMoreVisible = false;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "LoadMore error.");
            LoadMoreText = "Load More Stories...";
        }
        finally
        {
            IsLoadingMore = false;
        }
    }

    [RelayCommand]
    public async Task OpenArticleAsync(BriefingItem? item)
    {
        await _interactionService.OpenArticleAsync(item);
    }

    [RelayCommand]
    public async Task OpenVideoAsync(VideoStoryItem? video)
    {
        await _interactionService.OpenVideoAsync(video);
    }

    [RelayCommand]
    public void ToggleBookmark(BriefingItem? item)
    {
        _interactionService.ToggleBookmark(item);
    }

    [RelayCommand]
    public async Task ShareArticleAsync(BriefingItem? item)
    {
        await _interactionService.ShareArticleAsync(item);
    }

    [RelayCommand]
    public async Task ShareArticleOnXAsync(BriefingItem? item)
    {
        await _interactionService.ShareArticleOnXAsync(item);
    }

    [RelayCommand]
    public async Task ShareArticleOnWhatsAppAsync(BriefingItem? item)
    {
        await _interactionService.ShareArticleOnWhatsAppAsync(item);
    }

    // ── Internal Helpers ──────────────────────────────────────────

    private async Task LoadFromCacheAsync()
    {
        try
        {
            var categories = await _storyRepository.GetCachedBriefingAsync(days: 14);
            if (categories.Count > 0)
            {
                _allItems = SortStoriesByDateDescending(categories.SelectMany(c => c.Top));
            }
            else
            {
                var cached = Preferences.Get(AppPreferenceKeys.LastBriefing, string.Empty);
                if (!string.IsNullOrWhiteSpace(cached))
                {
                    var legacyCategories = JsonSerializer.Deserialize<List<BriefingCategory>>(cached, JsonOptions);
                    _allItems = SortStoriesByDateDescending(legacyCategories?.SelectMany(c => c.Top) ?? []);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load cached briefing from SQLite in DiscoverViewModel.");
            _allItems = [];
        }

        var cachedVideos = Preferences.Get(AppPreferenceKeys.LastTrendingVideos, string.Empty);
        if (!string.IsNullOrWhiteSpace(cachedVideos))
        {
            try
            {
                _trendingVideos = JsonSerializer.Deserialize<List<VideoStoryItem>>(cachedVideos, JsonOptions) ?? [];
                TrendingVideos = new ObservableCollection<VideoStoryItem>(_trendingVideos);
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "Failed to deserialize cached trending videos.");
            }
        }

        if (_trendingVideos.Count == 0)
        {
            _trendingVideos = MainViewModel.GetFallbackVideoStories();
        }

        TrendingVideos.Clear();
        foreach (var v in _trendingVideos)
        {
            TrendingVideos.Add(v);
        }

        if (TrendingStories.Count == 0 && _allItems.Count > 0)
        {
            var fallbackStories = MainViewModel.BuildFallbackTrendingStories(_allItems, 8);
            if (fallbackStories.Count > 0)
            {
                TrendingStories = new ObservableCollection<TrendingStoryItem>(fallbackStories);
                HasTrendingStories = true;
            }
        }

        UpdateTrendingVisibility();
    }

    private async Task LoadTrendingVideosAsync()
    {
        try
        {
            EnsureApiBaseUrl();

            var videos = await _apiClient.GetTrendingVideoStoriesAsync(15);
            if (videos.Count > 0)
            {
                _trendingVideos = videos;
                TrendingVideos.Clear();
                foreach (var v in videos)
                {
                    TrendingVideos.Add(v);
                }
                Preferences.Set(AppPreferenceKeys.LastTrendingVideos, JsonSerializer.Serialize(videos, JsonOptions));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error loading trending videos.");
        }
        finally
        {
            UpdateTrendingVisibility();
        }
    }

    public async Task LoadTrendingStoriesAsync(CancellationToken ct = default)
    {
        try
        {
            EnsureApiBaseUrl();
            var stories = await _apiClient.GetTrendingStoriesAsync(limit: 10, windowHours: 72, cancellationToken: ct);
            if (stories.Count == 0 && _allItems.Count > 0)
            {
                stories = MainViewModel.BuildFallbackTrendingStories(_allItems, 8);
            }

            if (stories.Count > 0)
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    TrendingStories = new ObservableCollection<TrendingStoryItem>(stories);
                    HasTrendingStories = true;
                    UpdateTrendingVisibility();
                });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to load trending stories in DiscoverViewModel.");
            if (TrendingStories.Count == 0 && _allItems.Count > 0)
            {
                var fallback = MainViewModel.BuildFallbackTrendingStories(_allItems, 8);
                if (fallback.Count > 0)
                {
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        TrendingStories = new ObservableCollection<TrendingStoryItem>(fallback);
                        HasTrendingStories = true;
                        UpdateTrendingVisibility();
                    });
                }
            }
        }
    }

    private void UpdateTrendingVisibility()
    {
        var isAll = string.Equals(SelectedCategory, "All", StringComparison.OrdinalIgnoreCase);
        IsTrendingStoriesVisible = HasTrendingStories && isAll && !IsSearchMode;
        IsTrendingSectionVisible = TrendingVideos.Count > 0 && isAll && !IsSearchMode;
    }

    private async Task FetchSearchBatchAsync()
    {
        try
        {
            EnsureApiBaseUrl();

            string? catParam = null;
            if (!string.Equals(SelectedCategory, "All", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(SelectedCategory, "RecentlyRead", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(SelectedCategory, "KeywordAlerts", StringComparison.OrdinalIgnoreCase))
            {
                catParam = SelectedCategory;
            }

            var newItems = await _apiClient.GetArticlesAsync(
                search: SearchQuery,
                category: catParam,
                days: null,
                page: _searchPage,
                pageSize: 30,
                sortBy: "date");

            // Resilient fallback: if 0 results on page 1 and query had multiple words, try with the first 2 terms
            if (_searchPage == 1 && newItems.Count == 0 && SearchQuery.Contains(' '))
            {
                var fallbackQuery = string.Join(" ", SearchQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2));
                if (!string.Equals(fallbackQuery, SearchQuery, StringComparison.OrdinalIgnoreCase))
                {
                    var fallbackItems = await _apiClient.GetArticlesAsync(
                        search: fallbackQuery,
                        category: catParam,
                        days: null,
                        page: 1,
                        pageSize: 30,
                        sortBy: "date");
                    if (fallbackItems.Count > 0)
                    {
                        newItems = fallbackItems;
                    }
                }
            }

            // Offline / local cache fallback on page 1 when API returns no results
            if (_searchPage == 1 && newItems.Count == 0 && _allItems.Count > 0)
            {
                newItems = _allItems
                    .Where(i =>
                        (string.IsNullOrEmpty(catParam) || string.Equals(i.Category, catParam, StringComparison.OrdinalIgnoreCase)) &&
                        ((i.Title?.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase) ?? false) ||
                         (i.Summary?.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase) ?? false) ||
                         (i.Content?.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase) ?? false) ||
                         (i.Source?.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase) ?? false)))
                    .ToList();
            }

            if (_searchPage == 1)
            {
                _searchResults = SortStoriesByDateDescending(newItems);
            }
            else
            {
                var uniqueNew = newItems
                    .Where(a => !_searchResults.Any(existing => string.Equals(existing.Id, a.Id, StringComparison.OrdinalIgnoreCase)));
                _searchResults = SortStoriesByDateDescending(_searchResults.Concat(uniqueNew));
            }

            IsLoadMoreVisible = newItems.Count >= 30;
            LoadMoreText = "Load More Stories...";

            var title = string.IsNullOrEmpty(catParam)
                ? $"🔍 Search Results for \"{SearchQuery}\" ({_searchResults.Count})"
                : $"🔍 Search Results for \"{SearchQuery}\" in {catParam} ({_searchResults.Count})";

            UpdateFeedDisplay(_searchResults, title);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Search error for {Query}", SearchQuery);
            UpdateFeedDisplay(_searchResults, $"Search Results ({_searchResults.Count})");
        }
    }

    private void EnsureApiBaseUrl()
    {
        _apiClient.BaseUrl = AppNetworkConstants.GetConfiguredApiBaseUrl();
    }

    public static List<BriefingItem> SortStoriesByDateDescending(IEnumerable<BriefingItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items
            .OrderByDescending(i => i.PublishedAt ?? DateTime.MinValue)
            .ToList();
    }

    private void UpdateFeedDisplay(List<BriefingItem> items, string headerText)
    {
        if (items.Count == 0)
        {
            FilteredItems.Clear();
            IsEmptyStateVisible = true;
            IsResultsHeaderVisible = false;
            IsLoadMoreVisible = false;
            return;
        }

        IsEmptyStateVisible = false;
        IsResultsHeaderVisible = true;
        ResultsHeader = headerText;

        if (IsSearchMode)
        {
            FilteredItems.Clear();
            foreach (var item in items)
            {
                FilteredItems.Add(item);
            }
            return;
        }

        _displayedCategoryCount = Math.Min(CategoryBatchSize, items.Count);
        var initialBatch = items.Take(_displayedCategoryCount).ToList();
        FilteredItems.Clear();
        foreach (var item in initialBatch)
        {
            FilteredItems.Add(item);
        }

        IsLoadMoreVisible = _displayedCategoryCount < items.Count || _hasMoreCategoryPages;
        LoadMoreText = "Load More Stories...";

        foreach (var item in initialBatch)
        {
            if (item.IsSponsored && !item.IsAdMobPlaceholder && !string.IsNullOrWhiteSpace(item.Id) &&
                _trackedSponsorImpressions.Add(item.Id))
            {
                _ = _apiClient.TrackArticleImpressionAsync(item.Id);
            }
        }
    }

    private async Task<List<BriefingItem>> GetEligibleInFeedSponsorsAsync(string category, CancellationToken ct = default)
    {
        // Refresh cached in-feed sponsor pool at most once every 2 minutes
        if (_inFeedSponsors.Count == 0 || (DateTime.UtcNow - _sponsorsLoadedUtc) > TimeSpan.FromMinutes(2))
        {
            try
            {
                EnsureApiBaseUrl();
                var fetched = await _apiClient.GetSponsoredArticlesAsync(
                    platform: "Mobile",
                    zone: "MainPage_InFeed",
                    activeOnly: true,
                    cancellationToken: ct);

                var active = fetched
                    .Where(s => s.IsActiveSponsor &&
                                (string.IsNullOrWhiteSpace(s.TargetPlatform) ||
                                 s.TargetPlatform.Equals("All", StringComparison.OrdinalIgnoreCase) ||
                                 s.TargetPlatform.Equals("Mobile", StringComparison.OrdinalIgnoreCase)) &&
                                (string.IsNullOrWhiteSpace(s.PlacementZone) ||
                                 s.PlacementZone.Equals("MainPage_InFeed", StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                if (active.Count > 0 || Connectivity.Current.NetworkAccess == NetworkAccess.Internet)
                {
                    _inFeedSponsors = active;
                    _sponsorsLoadedUtc = DateTime.UtcNow;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Failed to load in-feed sponsors for Discover; falling back to cached sponsors.");
            }

            if (_inFeedSponsors.Count == 0 && _allItems.Count > 0)
            {
                _inFeedSponsors = _allItems
                    .Where(s => s.IsActiveSponsor &&
                                (string.IsNullOrWhiteSpace(s.TargetPlatform) ||
                                 s.TargetPlatform.Equals("All", StringComparison.OrdinalIgnoreCase) ||
                                 s.TargetPlatform.Equals("Mobile", StringComparison.OrdinalIgnoreCase)) &&
                                (string.IsNullOrWhiteSpace(s.PlacementZone) ||
                                 s.PlacementZone.Equals("MainPage_InFeed", StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }
        }

        if (string.IsNullOrWhiteSpace(category) || category.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            return _inFeedSponsors;
        }

        return _inFeedSponsors
            .Where(s => string.Equals(s.Category, category, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public void Dispose()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
    }
}
