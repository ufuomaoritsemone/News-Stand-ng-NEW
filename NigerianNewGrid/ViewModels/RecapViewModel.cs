using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using NigerianNewGrid.Services;
using NigerianNewsGrid.Client;
using NigerianNewsGrid.Client.Models;
using System.Collections.ObjectModel;

namespace NigerianNewGrid.ViewModels;

public partial class RecapViewModel(
    NewsApiClient apiClient,
    INewsPersistenceService persistence,
    ILogger<RecapViewModel> logger) : ObservableObject
{
    private WeeklyRecapDto? _currentRecap;

    [ObservableProperty]
    public partial string Title { get; set; } = "News Recap";

    [ObservableProperty]
    public partial string CadenceHeaderText { get; set; } = "DAILY & WEEKLY NEWS RECAP";

    [ObservableProperty]
    public partial string PersonalitiesHeadingText { get; set; } = "Prominent Personalities";

    [ObservableProperty]
    public partial string AudioBannerTitle { get; set; } = "Audio Recap Ready";

    [ObservableProperty]
    public partial string AudioBannerSubtitle { get; set; } = "Listen to this edition's curated narration";

    [ObservableProperty]
    public partial string SelectedCadence { get; set; } = "All";

    [ObservableProperty]
    public partial string EditorialIntro { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BylineText { get; set; } = "By News Stand NG Editorial Desk";

    [ObservableProperty]
    public partial string WeekRangeText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedCategory { get; set; } = "All";

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasAudio { get; set; }

    [ObservableProperty]
    public partial string? AudioUrl { get; set; }

    [ObservableProperty]
    public partial bool HasPersonalities { get; set; }

    public ObservableCollection<string> CadenceOptions { get; } = ["All", "Daily", "Weekly"];
    public ObservableCollection<RecapEditionSummaryDto> Editions { get; } = [];
    public ObservableCollection<string> Categories { get; } = [];
    public ObservableCollection<RecapPersonalityDto> Personalities { get; } = [];
    public ObservableCollection<RecapItemDto> VisibleItems { get; } = [];

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        HasError = false;
        ErrorMessage = string.Empty;

        try
        {
            var cadenceFilter = SelectedCadence.Equals("All", StringComparison.OrdinalIgnoreCase)
                ? null
                : SelectedCadence;

            // 1. Instant offline cache render (when loading default All view)
            if (cadenceFilter is null)
            {
                var cached = await persistence.GetCachedLatestRecapAsync();
                if (cached is not null && _currentRecap is null)
                {
                    ApplyRecap(cached);
                }
            }

            // 2. Fresh API load
            var latestTask = apiClient.GetLatestRecapAsync(cadence: cadenceFilter);
            var editionsTask = apiClient.GetRecapEditionsAsync(page: 1, pageSize: 16, cadence: cadenceFilter);
            await Task.WhenAll(latestTask, editionsTask);

            var latest = await latestTask;
            var editionsPage = await editionsTask;

            Editions.Clear();
            if (editionsPage?.Editions is { Count: > 0 })
            {
                foreach (var ed in editionsPage.Editions) Editions.Add(ed);
            }

            if (latest is not null)
            {
                ApplyRecap(latest);
                if (cadenceFilter is null)
                {
                    await persistence.SaveLatestRecapAsync(latest);
                }
            }
            else if (_currentRecap is null)
            {
                HasError = true;
                ErrorMessage = "No published News Recap is available yet for this filter. Pull to refresh soon.";
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load News Recap");
            if (_currentRecap is null)
            {
                HasError = true;
                ErrorMessage = "Could not load News Recap. Check your connection and try again.";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task SelectCadenceAsync(string? cadence)
    {
        var normalized = string.IsNullOrWhiteSpace(cadence) ? "All" : cadence;
        if (SelectedCadence.Equals(normalized, StringComparison.OrdinalIgnoreCase)) return;

        SelectedCadence = normalized;
        await LoadAsync();
    }

    [RelayCommand]
    public async Task SelectEditionAsync(RecapEditionSummaryDto? edition)
    {
        if (edition is null || string.IsNullOrWhiteSpace(edition.Slug)) return;
        IsBusy = true;
        try
        {
            var loaded = await apiClient.GetRecapBySlugAsync(edition.Slug);
            if (loaded is not null)
            {
                ApplyRecap(loaded);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load recap edition {Slug}", edition.Slug);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void SelectCategory(string? category)
    {
        SelectedCategory = string.IsNullOrWhiteSpace(category) ? "All" : category;
        RefreshVisibleItems();
    }

    [RelayCommand]
    public async Task OpenStoryAsync(RecapItemDto? item)
    {
        if (item is null) return;

        if (!string.IsNullOrWhiteSpace(item.StoryClusterSlug))
        {
            await Shell.Current.GoToAsync($"storycluster?slug={Uri.EscapeDataString(item.StoryClusterSlug)}");
            return;
        }

        if (!string.IsNullOrWhiteSpace(item.LeadArticleSlug))
        {
            var url = $"https://newsstand.ng/news/{item.LeadArticleSlug}";
            await Launcher.Default.OpenAsync(new Uri(url));
        }
    }

    [RelayCommand]
    public async Task PlayAudioRecapAsync()
    {
        if (string.IsNullOrWhiteSpace(AudioUrl)) return;
        try
        {
            await Launcher.Default.OpenAsync(new Uri(AudioUrl));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not launch recap audio URL");
        }
    }

    [RelayCommand]
    public async Task GoBackAsync()
    {
        await Shell.Current.GoToAsync("..");
    }

    private void ApplyRecap(WeeklyRecapDto recap)
    {
        _currentRecap = recap;
        Title = recap.Title;
        CadenceHeaderText = recap.IsDaily ? "DAILY NEWS RECAP" : "WEEKLY NEWS RECAP";
        PersonalitiesHeadingText = recap.IsDaily ? "Key Newsmakers Today" : "Prominent Personalities This Week";
        AudioBannerTitle = recap.IsDaily ? "Daily Audio Recap Ready" : "Weekly Audio Recap Ready";
        AudioBannerSubtitle = recap.IsDaily
            ? "Listen to today's curated narration"
            : "Listen to this week's curated narration";
        EditorialIntro = recap.EditorialIntro;
        BylineText = string.IsNullOrWhiteSpace(recap.AuthorRole)
            ? $"By {recap.AuthorName}"
            : $"By {recap.AuthorName} · {recap.AuthorRole}";
        WeekRangeText = recap.IsDaily
            ? $"{recap.WeekEndUtc.AddHours(1):MMM d, yyyy} ({recap.WeekKey})"
            : $"{recap.WeekStartUtc.AddHours(1):MMM d} – {recap.WeekEndUtc.AddHours(1):MMM d, yyyy} ({recap.WeekKey})";
        AudioUrl = recap.AudioUrl;
        HasAudio = !string.IsNullOrWhiteSpace(recap.AudioUrl);

        Categories.Clear();
        Categories.Add("All");
        foreach (var grp in recap.Categories)
        {
            Categories.Add(grp.Category);
        }

        Personalities.Clear();
        foreach (var p in recap.Personalities)
        {
            Personalities.Add(p);
        }
        HasPersonalities = Personalities.Count > 0;

        SelectedCategory = "All";
        RefreshVisibleItems();
    }

    private void RefreshVisibleItems()
    {
        VisibleItems.Clear();
        if (_currentRecap is null) return;

        var groups = SelectedCategory.Equals("All", StringComparison.OrdinalIgnoreCase)
            ? _currentRecap.Categories
            : _currentRecap.Categories.Where(c => c.Category.Equals(SelectedCategory, StringComparison.OrdinalIgnoreCase));

        foreach (var item in groups.SelectMany(g => g.Items))
        {
            VisibleItems.Add(NormalizeItemImageUrls(item));
        }
    }

    private RecapItemDto NormalizeItemImageUrls(RecapItemDto item)
    {
        var baseUrl = string.IsNullOrWhiteSpace(apiClient.BaseUrl)
            ? NewsApiClient.DefaultProductionUrl
            : apiClient.BaseUrl.TrimEnd('/');

        string? ResolveUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return url;
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return url;
            }
            return $"{baseUrl}/{url.TrimStart('/')}";
        }

        return item with
        {
            ComicImageUrl = ResolveUrl(item.ComicImageUrl),
            ImageUrl = ResolveUrl(item.ImageUrl)
        };
    }
}
