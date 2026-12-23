using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NewsApi.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;

namespace NewsApi.Services;

public partial class RecapComicService(
    IConfiguration config,
    IHttpClientFactory httpClientFactory,
    ISlugService slugService,
    ILogger<RecapComicService> logger,
    ISystemSettingsService? systemSettings = null,
    IAiAuditLogger? auditLogger = null) : IRecapComicService
{
    public const string DefaultImageModel = "gemini-3.1-flash-image-preview";
    private const int OutputWidth = 1200;
    private const int OutputHeight = 675;
    private const int WebpQuality = 82;
    private const int WatermarkHeight = 56;
    private const int WatermarkMargin = 20;
    private const float WatermarkOpacity = 0.78f;

    public string GetComicStorageFolder()
    {
        var folder = config["Recap:ComicStoragePath"]
            ?? config["Recap__ComicStoragePath"]
            ?? Environment.GetEnvironmentVariable("RECAP_COMIC_STORAGE_PATH")
            ?? Path.Combine(AppContext.BaseDirectory, "data", "recap_comics");

        Directory.CreateDirectory(folder);
        return folder;
    }

    public bool TryResolveComicFilePath(string fileName, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(fileName)) return false;

        // Path traversal hardening: reject any directory separators or non-.webp files
        var safeName = Path.GetFileName(fileName);
        if (!string.Equals(safeName, fileName, StringComparison.Ordinal) ||
            !safeName.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ||
            safeName.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var folder = Path.GetFullPath(GetComicStorageFolder());
        var candidate = Path.GetFullPath(Path.Combine(folder, safeName));
        if (!candidate.StartsWith(folder, StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate))
        {
            return false;
        }

        fullPath = candidate;
        return true;
    }

    public async Task<bool> IsComicAutoGenerateEnabledAsync(CancellationToken ct = default)
    {
        if (systemSettings is not null)
        {
            try
            {
                var dyn = await systemSettings.GetSettingAsync("Recap:ComicAutoGenerate", null, ct);
                if (!string.IsNullOrWhiteSpace(dyn) && bool.TryParse(dyn, out var parsed)) return parsed;
            }
            catch { }
        }

        var cfg = config["Recap:ComicAutoGenerate"]
            ?? config["Recap__ComicAutoGenerate"]
            ?? Environment.GetEnvironmentVariable("RECAP_COMIC_AUTO_GENERATE");
        if (!string.IsNullOrWhiteSpace(cfg) && bool.TryParse(cfg, out var enabled))
        {
            return enabled;
        }

        return true;
    }

    public async Task<string> ResolveImageModelAsync(string? overrideModel = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(overrideModel))
        {
            return overrideModel.Trim();
        }

        if (systemSettings is not null)
        {
            try
            {
                var dyn = await systemSettings.GetSettingAsync("Recap:ImageModel", null, ct);
                if (!string.IsNullOrWhiteSpace(dyn)) return dyn.Trim();
            }
            catch { }
        }

        return Environment.GetEnvironmentVariable("RECAP_IMAGE_MODEL")
            ?? config["Recap:ImageModel"]
            ?? config["Recap__ImageModel"]
            ?? DefaultImageModel;
    }

    public async Task<ComicGenerationResult> GenerateComicForItemAsync(
        WeeklyRecapItem item,
        string? customPrompt = null,
        string? imageModelOverride = null,
        CancellationToken ct = default)
    {
        var imageModel = await ResolveImageModelAsync(imageModelOverride, ct);
        var apiKey = await ResolveGeminiApiKeyAsync(ct);

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new ComicGenerationResult(
                Success: false,
                ComicImageUrl: null,
                ComicPrompt: customPrompt ?? item.ComicPrompt,
                ComicCaption: item.ComicCaption,
                ModelUsed: imageModel,
                UsedSymbolicFallback: false,
                ErrorMessage: "Gemini API key is not configured.");
        }

        // Step 1: Art direction (Tier 1 caricature prompt + Tier 2 symbolic fallback + witty HTML caption)
        var concept = await BuildComicConceptAsync(item, customPrompt, apiKey, ct);
        var usedSymbolicFallback = false;
        var finalPrompt = concept.CaricaturePrompt;

        // Step 2: Generate image bytes via Gemini Native Image REST API
        // Tier 1: Stylized editorial caricature
        var rawBytes = await GenerateImageBytesAsync(
            auditId: $"comic:{item.Id}:tier1",
            auditTitle: item.Headline,
            prompt: concept.CaricaturePrompt,
            apiKey: apiKey,
            imageModel: imageModel,
            ct: ct);

        // Tier 2: Automatic fallback to pure symbolic Nigerian editorial metaphor if safety-blocked or empty
        if (rawBytes is null || rawBytes.Length == 0)
        {
            logger.LogInformation(
                "Tier 1 editorial caricature returned empty/blocked for RecapItem {ItemId}; retrying with Tier 2 symbolic metaphor.",
                item.Id);
            usedSymbolicFallback = true;
            finalPrompt = concept.SymbolicPrompt;
            rawBytes = await GenerateImageBytesAsync(
                auditId: $"comic:{item.Id}:tier2-symbolic",
                auditTitle: item.Headline,
                prompt: concept.SymbolicPrompt,
                apiKey: apiKey,
                imageModel: imageModel,
                ct: ct);
        }

        if (rawBytes is null || rawBytes.Length == 0)
        {
            return new ComicGenerationResult(
                Success: false,
                ComicImageUrl: null,
                ComicPrompt: finalPrompt,
                ComicCaption: concept.Caption,
                ModelUsed: imageModel,
                UsedSymbolicFallback: usedSymbolicFallback,
                ErrorMessage: "Gemini image generation returned no image data on both caricature and symbolic attempts.");
        }

        // Step 3: Process via ImageSharp (1200x675 16:9, composite News Stand NG corner badge, WebP q=82)
        try
        {
            var previousUrl = item.ComicImageUrl;
            var comicUrl = await ProcessAndSaveWebpAsync(rawBytes, item.Slug, item.Headline, ct);
            TryDeleteOldComicFile(previousUrl, comicUrl);

            return new ComicGenerationResult(
                Success: true,
                ComicImageUrl: comicUrl,
                ComicPrompt: finalPrompt,
                ComicCaption: concept.Caption,
                ModelUsed: imageModel,
                UsedSymbolicFallback: usedSymbolicFallback);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to process and save WebP comic for RecapItem {ItemId}", item.Id);
            return new ComicGenerationResult(
                Success: false,
                ComicImageUrl: null,
                ComicPrompt: finalPrompt,
                ComicCaption: concept.Caption,
                ModelUsed: imageModel,
                UsedSymbolicFallback: usedSymbolicFallback,
                ErrorMessage: $"Image processing error: {ex.Message}");
        }
    }

    // ── Art Direction (Text LLM -> Visual Concept JSON) ──────────────────────

    private async Task<ComicConcept> BuildComicConceptAsync(
        WeeklyRecapItem item,
        string? customPrompt,
        string apiKey,
        CancellationToken ct)
    {
        var baseStyleSuffix =
            "Classic Nigerian newspaper editorial cartoon illustration, single-panel widescreen 16:9 composition, expressive black ink pen-and-crosshatching linework with warm muted editorial watercolor wash on cream newsprint paper. Strictly NO text, NO words, NO letters, NO speech bubbles, NO signs with writing anywhere in the artwork.";

        var fallbackSymbolic =
            $"A clever single-panel symbolic newspaper editorial cartoon conveying the idea of '{item.Headline}' in Nigeria ({item.Category}): expressive visual metaphor using iconic Nigerian landmarks, scales, vaults, or everyday market scenes without depicting specific real individuals. {baseStyleSuffix}";

        var fallbackCaricature =
            $"A witty single-panel Nigerian newspaper editorial cartoon conveying '{item.Headline}' ({item.Category}): expressive stylized editorial caricature and lively visual storytelling capturing the story's tension and stakes. {baseStyleSuffix}";

        var fallbackCaption = TrimToLength(
            !string.IsNullOrWhiteSpace(item.ComicCaption) ? item.ComicCaption : item.Headline,
            160);

        if (!string.IsNullOrWhiteSpace(customPrompt))
        {
            var enforcedCustom = customPrompt.Contains("NO text", StringComparison.OrdinalIgnoreCase)
                ? customPrompt.Trim()
                : $"{customPrompt.Trim()}. {baseStyleSuffix}";
            return new ComicConcept(enforcedCustom, fallbackSymbolic, fallbackCaption);
        }

        var textModel = await ResolveTextModelAsync(ct);
        var prompt = $$"""
        You are the Art Director for News Stand NG's Sunday Newspaper Editorial Cartoon desk.
        Turn the recapped news story below into TWO single-panel editorial cartoon image prompts and ONE punchy caption:

        1. `caricaturePrompt`: A vivid, witty single-panel classic newspaper editorial cartoon (bold black ink crosshatching + warm muted watercolor wash on cream newsprint, 16:9 landscape) that conveys the core idea of the story using stylized editorial caricature of the relevant public figures (if any) in an iconic Nigerian visual metaphor.
        2. `symbolicPrompt`: A 100% symbolic/archetypal fallback cartoon prompt with NO named real people (using clever visual metaphors like Naira scales, Abuja domes, market scenes, oil drums, court gavels, etc.) in the exact same ink-and-watercolor newspaper cartoon style.
        3. `caption`: A crisp, witty 1-sentence editorial newspaper caption (max 140 chars) that will be rendered in HTML below the cartoon.

        CRITICAL ART RULES:
        - Both image prompts MUST explicitly forbid any text, letters, numbers, words, labels, or speech bubbles inside the drawing.
        - Keep the bottom-right corner uncluttered for a small newspaper masthead badge.
        - Avoid gore, graphic violence, or hate symbols.

        Return ONLY valid JSON:
        {
          "caricaturePrompt": "...",
          "symbolicPrompt": "...",
          "caption": "..."
        }

        STORY:
        Category: {{item.Category}}
        Headline: {{item.Headline}}
        Summary: {{item.RecapSummary}}
        Story Excerpt: {{TrimToLength(item.StoryBody, 700)}}
        """;

        try
        {
            var endpoint = $"https://generativelanguage.googleapis.com/v1beta/models/{textModel}:generateContent?key={apiKey}";
            var payload = new
            {
                contents = new[] { new { parts = new[] { new { text = prompt } } } },
                generationConfig = new
                {
                    temperature = 0.6,
                    responseMimeType = "application/json"
                }
            };

            using var client = httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(30);
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await client.PostAsync(endpoint, content, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new ComicConcept(fallbackCaricature, fallbackSymbolic, fallbackCaption);
            }

            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var text = doc.RootElement
                .GetProperty("candidates")[0]
                .GetProperty("content")
                .GetProperty("parts")[0]
                .GetProperty("text")
                .GetString();

            var cleaned = ExtractJsonObject(text ?? string.Empty);
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                return new ComicConcept(fallbackCaricature, fallbackSymbolic, fallbackCaption);
            }

            using var conceptDoc = JsonDocument.Parse(cleaned);
            var root = conceptDoc.RootElement;
            var caricature = GetStringProp(root, "caricaturePrompt") ?? fallbackCaricature;
            var symbolic = GetStringProp(root, "symbolicPrompt") ?? fallbackSymbolic;
            var caption = TrimToLength(GetStringProp(root, "caption") ?? fallbackCaption, 280);

            if (!caricature.Contains("NO text", StringComparison.OrdinalIgnoreCase))
                caricature += $" {baseStyleSuffix}";
            if (!symbolic.Contains("NO text", StringComparison.OrdinalIgnoreCase))
                symbolic += $" {baseStyleSuffix}";

            return new ComicConcept(caricature, symbolic, caption);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Art Director prompt generation failed for RecapItem {ItemId}; using deterministic prompt.", item.Id);
            return new ComicConcept(fallbackCaricature, fallbackSymbolic, fallbackCaption);
        }
    }

    // ── Gemini Native Image REST Call ────────────────────────────────────────

    private async Task<byte[]?> GenerateImageBytesAsync(
        string auditId,
        string auditTitle,
        string prompt,
        string apiKey,
        string imageModel,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (auditLogger is not null)
            {
                await auditLogger.LogGeminiRequestAsync(
                    auditId,
                    auditTitle,
                    imageModel,
                    TrimToLength(prompt, 300),
                    prompt.Length,
                    0.7,
                    ct);
            }

            var endpoint = $"https://generativelanguage.googleapis.com/v1beta/models/{imageModel}:generateContent?key={apiKey}";
            var payload = new
            {
                contents = new[]
                {
                    new
                    {
                        role = "user",
                        parts = new[] { new { text = prompt } }
                    }
                },
                generationConfig = new
                {
                    responseModalities = new[] { "TEXT", "IMAGE" },
                    imageConfig = new
                    {
                        aspectRatio = "16:9"
                    }
                }
            };

            using var client = httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(75);
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await client.PostAsync(endpoint, content, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            sw.Stop();

            if (!resp.IsSuccessStatusCode)
            {
                logger.LogWarning("Gemini image API ({Model}) returned HTTP {Status} for {AuditId}: {Body}",
                    imageModel, (int)resp.StatusCode, auditId, TrimToLength(body, 300));
                if (auditLogger is not null)
                {
                    await auditLogger.LogGeminiErrorAsync(auditId, auditTitle, imageModel, sw.ElapsedMilliseconds, (int)resp.StatusCode, resp.ReasonPhrase, TrimToLength(body, 500), null, ct);
                }
                return null;
            }

            var bytes = ExtractImageBytesFromGeminiResponse(body);
            if (bytes is { Length: > 0 } && auditLogger is not null)
            {
                await auditLogger.LogGeminiSuccessAsync(
                    auditId,
                    auditTitle,
                    imageModel,
                    sw.ElapsedMilliseconds,
                    1, 0, 0, 0,
                    $"Generated {bytes.Length} raw comic bytes",
                    ct);
            }

            return bytes;
        }
        catch (Exception ex)
        {
            sw.Stop();
            logger.LogWarning(ex, "Gemini image generation failed for {AuditId} ({Model}).", auditId, imageModel);
            if (auditLogger is not null)
            {
                await auditLogger.LogGeminiErrorAsync(auditId, auditTitle, imageModel, sw.ElapsedMilliseconds, null, ex.Message, null, ex, ct);
            }
            return null;
        }
    }

    private static byte[]? ExtractImageBytesFromGeminiResponse(string responseJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseJson);
            if (!doc.RootElement.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var candidate in candidates.EnumerateArray())
            {
                if (!candidate.TryGetProperty("content", out var content) ||
                    !content.TryGetProperty("parts", out var parts) ||
                    parts.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var part in parts.EnumerateArray())
                {
                    JsonElement inlineData;
                    if (part.TryGetProperty("inlineData", out inlineData) ||
                        part.TryGetProperty("inline_data", out inlineData))
                    {
                        if (inlineData.TryGetProperty("data", out var dataProp) &&
                            dataProp.ValueKind == JsonValueKind.String)
                        {
                            var b64 = dataProp.GetString();
                            if (!string.IsNullOrWhiteSpace(b64))
                            {
                                return Convert.FromBase64String(b64);
                            }
                        }
                    }
                }
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    // ── ImageSharp 1200x675 WebP + Corner Badge Processing ───────────────────

    private async Task<string> ProcessAndSaveWebpAsync(
        byte[] rawImageBytes,
        string? storySlug,
        string headline,
        CancellationToken ct)
    {
        var storageFolder = GetComicStorageFolder();
        var cleanBase = slugService.GenerateSlug(!string.IsNullOrWhiteSpace(storySlug) ? storySlug : headline, 72);
        if (string.IsNullOrWhiteSpace(cleanBase)) cleanBase = "recap-comic";
        var shortHash = Guid.NewGuid().ToString("N")[..6];
        var fileName = $"{cleanBase}-{shortHash}.webp";
        var fullPath = Path.Combine(storageFolder, fileName);

        using var image = Image.Load(rawImageBytes);
        image.Mutate(ctx =>
        {
            ctx.Resize(new ResizeOptions
            {
                Size = new Size(OutputWidth, OutputHeight),
                Mode = ResizeMode.Crop,
                Position = AnchorPositionMode.Center
            });
        });

        // Composite subtle News Stand NG corner badge if watermark asset is present
        var watermarkPath = Path.Combine(AppContext.BaseDirectory, "Assets", "watermark-logo.png");
        if (File.Exists(watermarkPath))
        {
            try
            {
                using var badge = await Image.LoadAsync(watermarkPath, ct);
                var targetWidth = Math.Max(1, (int)Math.Round(badge.Width * (WatermarkHeight / (double)badge.Height)));
                badge.Mutate(ctx => ctx.Resize(targetWidth, WatermarkHeight));

                var x = Math.Max(0, image.Width - badge.Width - WatermarkMargin);
                var y = Math.Max(0, image.Height - badge.Height - WatermarkMargin);
                image.Mutate(ctx => ctx.DrawImage(badge, new Point(x, y), WatermarkOpacity));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not composite watermark badge onto comic; saving clean artwork.");
            }
        }

        var encoder = new WebpEncoder
        {
            Quality = WebpQuality,
            FileFormat = WebpFileFormatType.Lossy
        };
        await image.SaveAsWebpAsync(fullPath, encoder, ct);

        return $"/api/v1/recap/comics/{fileName}";
    }

    private void TryDeleteOldComicFile(string? previousComicImageUrl, string newComicImageUrl)
    {
        if (string.IsNullOrWhiteSpace(previousComicImageUrl) ||
            string.Equals(previousComicImageUrl, newComicImageUrl, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        const string prefix = "/api/v1/recap/comics/";
        var idx = previousComicImageUrl.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return;

        var oldFileName = previousComicImageUrl[(idx + prefix.Length)..].Split('?')[0];
        if (TryResolveComicFilePath(oldFileName, out var oldFullPath))
        {
            try { File.Delete(oldFullPath); }
            catch (Exception ex) { logger.LogDebug(ex, "Non-fatal: could not remove old comic file {File}", oldFullPath); }
        }
    }

    // ── Config & JSON Helpers ────────────────────────────────────────────────

    private async Task<string?> ResolveGeminiApiKeyAsync(CancellationToken ct)
    {
        if (systemSettings is not null)
        {
            try
            {
                var dyn = await systemSettings.GetSettingAsync("Gemini:ApiKey", null, ct);
                if (!string.IsNullOrWhiteSpace(dyn) && !dyn.Contains('•') && !dyn.Contains("***"))
                    return dyn.Trim().Trim('"', '\'');
            }
            catch { }
        }

        var key = config["Gemini:ApiKey"] ?? config["Gemini__ApiKey"] ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        return !string.IsNullOrWhiteSpace(key) && !key.Contains('•') && !key.Contains("***") ? key.Trim().Trim('"', '\'') : null;
    }

    private async Task<string> ResolveTextModelAsync(CancellationToken ct)
    {
        if (systemSettings is not null)
        {
            try
            {
                var dyn = await systemSettings.GetSettingAsync("Gemini:Model", null, ct);
                if (!string.IsNullOrWhiteSpace(dyn)) return dyn.Trim();
            }
            catch { }
        }

        return Environment.GetEnvironmentVariable("GEMINI_MODEL") ?? config["Gemini:Model"] ?? "gemini-3.1-flash-lite";
    }

    private static string? ExtractJsonObject(string raw)
    {
        var cleaned = raw.Trim();
        if (cleaned.StartsWith("```"))
        {
            cleaned = MarkdownFenceRegex().Replace(cleaned, "").Trim();
        }
        int start = cleaned.IndexOf('{');
        int end = cleaned.LastIndexOf('}');
        return start >= 0 && end > start ? cleaned[start..(end + 1)] : null;
    }

    private static string? GetStringProp(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String) return null;
        var val = prop.GetString();
        return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
    }

    private static string TrimToLength(string? text, int maxLen)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Length <= maxLen ? text : text[..(maxLen - 1)].TrimEnd() + "…";
    }

    [GeneratedRegex(@"^```(?:json)?\s*|\s*```$", RegexOptions.Singleline)]
    private static partial Regex MarkdownFenceRegex();

    private sealed record ComicConcept(string CaricaturePrompt, string SymbolicPrompt, string Caption);
}
