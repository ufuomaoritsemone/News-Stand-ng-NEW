using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.Net.Http.Json;
using System.Text.Json;

namespace AdminDashboard.Pages;

[Authorize(Roles = "Administrator")]
public class RecapsModel(
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<RecapsModel> logger) : PageModel
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public List<RecapEditionSummaryVm> Editions { get; set; } = [];
    public WeeklyRecapDetailVm? SelectedRecap { get; set; }
    public string PublicSiteUrl => (configuration["PublicSiteUrl"] ?? "https://newsstand.ng").TrimEnd('/');

    [BindProperty(SupportsGet = true)]
    public string? Id { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? CadenceFilter { get; set; }

    [BindProperty]
    public EditRecapForm Form { get; set; } = new();

    [BindProperty]
    public bool ForceRegenerate { get; set; }

    [BindProperty]
    public string? GenerateCadence { get; set; }

    [BindProperty]
    public string? ImageModelOverride { get; set; }

    public bool IsSundayWatNow
    {
        get
        {
            var wat = DateTime.UtcNow.AddHours(1);
            return wat.DayOfWeek == DayOfWeek.Sunday;
        }
    }

    public string ResolveComicPreviewUrl(string? comicUrl)
    {
        if (string.IsNullOrWhiteSpace(comicUrl)) return string.Empty;
        if (comicUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            comicUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return comicUrl;
        }
        return $"{ApiBase}/{comicUrl.TrimStart('/')}";
    }

    private string ApiBase => (configuration["ApiBaseUrl"] ?? "http://localhost:56193").TrimEnd('/');

    public async Task OnGetAsync()
    {
        await LoadEditionsAsync();
        if (!string.IsNullOrWhiteSpace(Id))
        {
            await LoadSelectedRecapAsync(Id);
        }
        else if (Editions.Count > 0)
        {
            var firstPending = Editions.FirstOrDefault(e => e.Status == "PendingReview") ?? Editions[0];
            await LoadSelectedRecapAsync(firstPending.Id);
        }
    }

    public async Task<IActionResult> OnPostGenerateAsync(string? cadence = null)
    {
        var targetCadence = string.Equals(cadence ?? GenerateCadence, "Daily", StringComparison.OrdinalIgnoreCase)
            ? "Daily"
            : "Weekly";
        var client = httpClientFactory.CreateClient("NewsApiClient");
        try
        {
            var resp = await client.PostAsJsonAsync($"{ApiBase}/api/v1/recap/generate", new
            {
                cadence = targetCadence,
                forceRegenerate = ForceRegenerate,
                publishImmediately = false,
                allowSundayDailyOverride = targetCadence == "Daily"
            });

            if (resp.IsSuccessStatusCode)
            {
                var created = await resp.Content.ReadFromJsonAsync<WeeklyRecapDetailVm>(JsonOptions);
                var label = string.Equals(created?.Cadence, "Daily", StringComparison.OrdinalIgnoreCase) ? "Daily" : "Weekly";
                TempData["Message"] = $"Generated {label} Recap draft ({created?.WeekKey}) with status {created?.Status}.";
                return RedirectToPage("/Recaps", new { id = created?.Id, cadenceFilter = CadenceFilter });
            }

            var err = await resp.Content.ReadAsStringAsync();
            TempData["Error"] = $"Failed to generate {targetCadence} recap: HTTP {(int)resp.StatusCode} - {err}";
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error generating {Cadence} Recap from AdminDashboard.", targetCadence);
            TempData["Error"] = $"Error generating recap: {ex.Message}";
        }

        return RedirectToPage("/Recaps", new { cadenceFilter = CadenceFilter });
    }

    public async Task<IActionResult> OnPostSaveAsync()
    {
        if (string.IsNullOrWhiteSpace(Form.Id)) return RedirectToPage("/Recaps");

        var client = httpClientFactory.CreateClient("NewsApiClient");
        try
        {
            var payload = new
            {
                title = Form.Title,
                metaDescription = Form.MetaDescription,
                editorialIntro = Form.EditorialIntro,
                editorNote = Form.EditorNote,
                authorName = Form.AuthorName,
                authorRole = Form.AuthorRole,
                items = Form.Items.Select(i => new
                {
                    id = i.Id,
                    category = i.Category,
                    rank = i.Rank,
                    headline = i.Headline,
                    recapSummary = i.RecapSummary,
                    storyBody = i.StoryBody,
                    isMultiWeekThread = i.IsMultiWeekThread,
                    originContext = i.OriginContext,
                    weeklyDevelopment = i.WeeklyDevelopment,
                    currentOutcome = i.CurrentOutcome,
                    comicPrompt = i.ComicPrompt,
                    comicCaption = i.ComicCaption,
                    remove = i.Remove
                }).ToList(),
                personalities = Form.Personalities.Select(p => new
                {
                    id = p.Id,
                    rank = p.Rank,
                    name = p.Name,
                    roleOrTitle = p.RoleOrTitle,
                    primaryCategory = p.PrimaryCategory,
                    whatHappened = p.WhatHappened,
                    whereItWent = p.WhereItWent,
                    remove = p.Remove
                }).ToList()
            };

            var resp = await client.PutAsJsonAsync($"{ApiBase}/api/v1/recap/admin/{Form.Id}", payload);
            if (resp.IsSuccessStatusCode)
            {
                TempData["Message"] = "News Recap draft saved successfully.";
            }
            else
            {
                var err = await resp.Content.ReadAsStringAsync();
                TempData["Error"] = $"Failed to save draft: HTTP {(int)resp.StatusCode} - {err}";
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error saving WeeklyRecap {Id}", Form.Id);
            TempData["Error"] = $"Error saving draft: {ex.Message}";
        }

        return RedirectToPage("/Recaps", new { id = Form.Id });
    }

    public async Task<IActionResult> OnPostRewriteItemAsync(string recapId, string itemId)
    {
        if (string.IsNullOrWhiteSpace(recapId) || string.IsNullOrWhiteSpace(itemId))
            return RedirectToPage("/Recaps");

        var client = httpClientFactory.CreateClient("NewsApiClient");
        try
        {
            var resp = await client.PostAsync($"{ApiBase}/api/v1/recap/admin/{recapId}/items/{itemId}/rewrite", null);
            if (resp.IsSuccessStatusCode)
            {
                var updated = await resp.Content.ReadFromJsonAsync<RecapItemVm>(JsonOptions);
                TempData["Message"] = $"Rewrote story with {updated?.NarrativeEngine ?? "Gemini"}: \"{updated?.Headline}\"";
            }
            else
            {
                var err = await resp.Content.ReadAsStringAsync();
                TempData["Error"] = $"Gemini rewrite failed: HTTP {(int)resp.StatusCode} - {err}";
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error rewriting story {ItemId} in recap {RecapId}", itemId, recapId);
            TempData["Error"] = $"Error rewriting story: {ex.Message}";
        }

        return RedirectToPage("/Recaps", new { id = recapId });
    }

    public async Task<IActionResult> OnPostGenerateComicAsync(string recapId, string itemId)
    {
        if (string.IsNullOrWhiteSpace(recapId) || string.IsNullOrWhiteSpace(itemId))
            return RedirectToPage("/Recaps");

        var client = httpClientFactory.CreateClient("NewsApiClient");
        try
        {
            var editedItem = Form.Items.FirstOrDefault(x => x.Id == itemId);
            var payload = new
            {
                customPrompt = string.IsNullOrWhiteSpace(editedItem?.ComicPrompt) ? null : editedItem.ComicPrompt.Trim(),
                imageModel = string.IsNullOrWhiteSpace(ImageModelOverride) ? null : ImageModelOverride.Trim(),
                forceRegenerate = true
            };

            var resp = await client.PostAsJsonAsync($"{ApiBase}/api/v1/recap/admin/{recapId}/items/{itemId}/comic", payload);
            if (resp.IsSuccessStatusCode)
            {
                var updated = await resp.Content.ReadFromJsonAsync<RecapItemVm>(JsonOptions);
                TempData["Message"] = updated?.ComicStatus == "Ready"
                    ? $"Generated newspaper comic for \"{updated.Headline}\"."
                    : $"Comic generation finished with status: {updated?.ComicStatus ?? "Failed"}. Check Gemini API key/model.";
            }
            else
            {
                var err = await resp.Content.ReadAsStringAsync();
                TempData["Error"] = $"Comic generation failed: HTTP {(int)resp.StatusCode} - {err}";
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error generating comic for item {ItemId} in recap {RecapId}", itemId, recapId);
            TempData["Error"] = $"Error generating comic: {ex.Message}";
        }

        return RedirectToPage("/Recaps", new { id = recapId });
    }

    public async Task<IActionResult> OnPostGenerateAllComicsAsync(string recapId, bool forceRegenerate = false)
    {
        if (string.IsNullOrWhiteSpace(recapId)) return RedirectToPage("/Recaps");

        var client = httpClientFactory.CreateClient("NewsApiClient");
        try
        {
            var qs = $"forceRegenerate={forceRegenerate.ToString().ToLowerInvariant()}";
            if (!string.IsNullOrWhiteSpace(ImageModelOverride))
            {
                qs += $"&imageModel={Uri.EscapeDataString(ImageModelOverride.Trim())}";
            }

            var resp = await client.PostAsync($"{ApiBase}/api/v1/recap/admin/{recapId}/comics/generate-all?{qs}", null);
            if (resp.IsSuccessStatusCode)
            {
                var summary = await resp.Content.ReadFromJsonAsync<GenerateAllComicsVm>(JsonOptions);
                TempData["Message"] = $"Edition comic generation complete: {summary?.GeneratedCount ?? 0} generated, {summary?.SkippedCount ?? 0} skipped, {summary?.FailedCount ?? 0} failed.";
            }
            else
            {
                var err = await resp.Content.ReadAsStringAsync();
                TempData["Error"] = $"Batch comic generation failed: HTTP {(int)resp.StatusCode} - {err}";
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error generating all comics for recap {RecapId}", recapId);
            TempData["Error"] = $"Error generating all comics: {ex.Message}";
        }

        return RedirectToPage("/Recaps", new { id = recapId });
    }

    public async Task<IActionResult> OnPostPublishAsync()
    {
        if (string.IsNullOrWhiteSpace(Form.Id)) return RedirectToPage("/Recaps");

        var client = httpClientFactory.CreateClient("NewsApiClient");
        try
        {
            // Save edits first, then publish
            await OnPostSaveAsync();

            var reviewer = User.Identity?.Name ?? Form.AuthorName ?? "Admin Editor";
            var resp = await client.PostAsJsonAsync($"{ApiBase}/api/v1/recap/admin/{Form.Id}/publish", new
            {
                reviewedBy = reviewer,
                authorName = string.IsNullOrWhiteSpace(Form.AuthorName) ? reviewer : Form.AuthorName,
                authorRole = Form.AuthorRole,
                editorNote = Form.EditorNote
            });

            if (resp.IsSuccessStatusCode)
            {
                TempData["Message"] = "News Recap approved, published live, and submitted to IndexNow!";
            }
            else
            {
                var err = await resp.Content.ReadAsStringAsync();
                TempData["Error"] = $"Failed to publish: HTTP {(int)resp.StatusCode} - {err}";
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error publishing WeeklyRecap {Id}", Form.Id);
            TempData["Error"] = $"Error publishing recap: {ex.Message}";
        }

        return RedirectToPage("/Recaps", new { id = Form.Id });
    }

    private async Task LoadEditionsAsync()
    {
        var client = httpClientFactory.CreateClient("NewsApiClient");
        try
        {
            var qs = "page=1&pageSize=30";
            if (!string.IsNullOrWhiteSpace(CadenceFilter) && !CadenceFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                qs += $"&cadence={Uri.EscapeDataString(CadenceFilter.Trim())}";
            }

            var resp = await client.GetAsync($"{ApiBase}/api/v1/recap/admin/list?{qs}");
            if (resp.IsSuccessStatusCode)
            {
                var page = await resp.Content.ReadFromJsonAsync<RecapEditionsPageVm>(JsonOptions);
                Editions = page?.Editions ?? [];
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not load News Recap editions.");
            TempData["Error"] = $"Could not load News Recaps from API: {ex.Message}";
        }
    }

    private async Task LoadSelectedRecapAsync(string id)
    {
        var client = httpClientFactory.CreateClient("NewsApiClient");
        try
        {
            var resp = await client.GetAsync($"{ApiBase}/api/v1/recap/admin/{id}");
            if (!resp.IsSuccessStatusCode) return;

            SelectedRecap = await resp.Content.ReadFromJsonAsync<WeeklyRecapDetailVm>(JsonOptions);
            if (SelectedRecap is null) return;

            Form = new EditRecapForm
            {
                Id = SelectedRecap.Id,
                Title = SelectedRecap.Title,
                MetaDescription = SelectedRecap.MetaDescription,
                EditorialIntro = SelectedRecap.EditorialIntro,
                EditorNote = SelectedRecap.EditorNote,
                AuthorName = SelectedRecap.AuthorName,
                AuthorRole = SelectedRecap.AuthorRole,
                Items = SelectedRecap.Categories
                    .SelectMany(c => c.Items)
                    .Select(i => new EditRecapItemInput
                    {
                        Id = i.Id,
                        Slug = i.Slug,
                        Category = i.Category,
                        Rank = i.Rank,
                        Headline = i.Headline,
                        RecapSummary = i.RecapSummary,
                        StoryBody = i.StoryBody,
                        Keywords = i.Keywords ?? [],
                        NarrativeEngine = i.NarrativeEngine,
                        IsMultiWeekThread = i.IsMultiWeekThread,
                        OriginContext = i.OriginContext,
                        WeeklyDevelopment = i.WeeklyDevelopment,
                        CurrentOutcome = i.CurrentOutcome,
                        ComicImageUrl = i.ComicImageUrl,
                        ComicPrompt = i.ComicPrompt,
                        ComicCaption = i.ComicCaption,
                        ComicStatus = i.ComicStatus,
                        SourceCount = i.SourceCount,
                        StoryClusterSlug = i.StoryClusterSlug
                    }).ToList(),
                Personalities = SelectedRecap.Personalities
                    .Select(p => new EditRecapPersonalityInput
                    {
                        Id = p.Id,
                        Rank = p.Rank,
                        Name = p.Name,
                        RoleOrTitle = p.RoleOrTitle,
                        PrimaryCategory = p.PrimaryCategory,
                        WhatHappened = p.WhatHappened,
                        WhereItWent = p.WhereItWent,
                        MentionCount = p.MentionCount
                    }).ToList()
            };
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not load WeeklyRecap {Id}", id);
        }
    }

    public sealed class RecapEditionsPageVm
    {
        public List<RecapEditionSummaryVm> Editions { get; set; } = [];
    }

    public sealed class RecapEditionSummaryVm
    {
        public string Id { get; set; } = string.Empty;
        public string Cadence { get; set; } = "Weekly";
        public string WeekKey { get; set; } = string.Empty;
        public string Slug { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public DateTime WeekStartUtc { get; set; }
        public DateTime WeekEndUtc { get; set; }
        public string AuthorName { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string MediaStatus { get; set; } = string.Empty;
        public bool IsAutoPublished { get; set; }
        public DateTime? AutoPublishAtUtc { get; set; }
        public DateTime? PublishedAtUtc { get; set; }
        public int StoryCount { get; set; }
        public int PersonalityCount { get; set; }
    }

    public sealed class WeeklyRecapDetailVm
    {
        public string Id { get; set; } = string.Empty;
        public string Cadence { get; set; } = "Weekly";
        public string WeekKey { get; set; } = string.Empty;
        public string Slug { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string? MetaDescription { get; set; }
        public DateTime WeekStartUtc { get; set; }
        public DateTime WeekEndUtc { get; set; }
        public string EditorialIntro { get; set; } = string.Empty;
        public string? EditorNote { get; set; }
        public string AuthorName { get; set; } = string.Empty;
        public string? AuthorRole { get; set; }
        public string? ReviewedBy { get; set; }
        public DateTime? ReviewedAtUtc { get; set; }
        public DateTime? AutoPublishAtUtc { get; set; }
        public bool IsAutoPublished { get; set; }
        public string Status { get; set; } = string.Empty;
        public string MediaStatus { get; set; } = string.Empty;
        public DateTime? PublishedAtUtc { get; set; }
        public List<RecapCategoryGroupVm> Categories { get; set; } = [];
        public List<RecapPersonalityVm> Personalities { get; set; } = [];
    }

    public sealed class RecapCategoryGroupVm
    {
        public string Category { get; set; } = string.Empty;
        public List<RecapItemVm> Items { get; set; } = [];
    }

    public sealed class RecapItemVm
    {
        public string Id { get; set; } = string.Empty;
        public string Slug { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public int Rank { get; set; }
        public string Headline { get; set; } = string.Empty;
        public string RecapSummary { get; set; } = string.Empty;
        public string StoryBody { get; set; } = string.Empty;
        public List<string> Keywords { get; set; } = [];
        public string NarrativeEngine { get; set; } = "Extractive-Fallback";
        public bool IsMultiWeekThread { get; set; }
        public string? OriginContext { get; set; }
        public string? WeeklyDevelopment { get; set; }
        public string? CurrentOutcome { get; set; }
        public string? ComicImageUrl { get; set; }
        public string? ComicPrompt { get; set; }
        public string? ComicCaption { get; set; }
        public string ComicStatus { get; set; } = "None";
        public int SourceCount { get; set; }
        public string? StoryClusterSlug { get; set; }
    }

    public sealed class GenerateAllComicsVm
    {
        public int GeneratedCount { get; set; }
        public int FailedCount { get; set; }
        public int SkippedCount { get; set; }
    }

    public sealed class RecapPersonalityVm
    {
        public string Id { get; set; } = string.Empty;
        public int Rank { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? RoleOrTitle { get; set; }
        public string PrimaryCategory { get; set; } = string.Empty;
        public int MentionCount { get; set; }
        public string WhatHappened { get; set; } = string.Empty;
        public string WhereItWent { get; set; } = string.Empty;
    }

    public sealed class EditRecapForm
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string? MetaDescription { get; set; }
        public string EditorialIntro { get; set; } = string.Empty;
        public string? EditorNote { get; set; }
        public string AuthorName { get; set; } = string.Empty;
        public string? AuthorRole { get; set; }
        public List<EditRecapItemInput> Items { get; set; } = [];
        public List<EditRecapPersonalityInput> Personalities { get; set; } = [];
    }

    public sealed class EditRecapItemInput
    {
        public string Id { get; set; } = string.Empty;
        public string Slug { get; set; } = string.Empty;
        public string Category { get; set; } = "Politics";
        public int Rank { get; set; }
        public string Headline { get; set; } = string.Empty;
        public string RecapSummary { get; set; } = string.Empty;
        public string StoryBody { get; set; } = string.Empty;
        public List<string> Keywords { get; set; } = [];
        public string NarrativeEngine { get; set; } = "Extractive-Fallback";
        public bool IsMultiWeekThread { get; set; }
        public string? OriginContext { get; set; }
        public string? WeeklyDevelopment { get; set; }
        public string? CurrentOutcome { get; set; }
        public string? ComicImageUrl { get; set; }
        public string? ComicPrompt { get; set; }
        public string? ComicCaption { get; set; }
        public string ComicStatus { get; set; } = "None";
        public int SourceCount { get; set; }
        public string? StoryClusterSlug { get; set; }
        public bool Remove { get; set; }
    }

    public sealed class EditRecapPersonalityInput
    {
        public string Id { get; set; } = string.Empty;
        public int Rank { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? RoleOrTitle { get; set; }
        public string PrimaryCategory { get; set; } = "Politics";
        public string WhatHappened { get; set; } = string.Empty;
        public string WhereItWent { get; set; } = string.Empty;
        public int MentionCount { get; set; }
        public bool Remove { get; set; }
    }
}
