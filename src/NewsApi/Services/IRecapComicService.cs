using NewsApi.Models;

namespace NewsApi.Services;

public record ComicGenerationResult(
    bool Success,
    string? ComicImageUrl,
    string? ComicPrompt,
    string? ComicCaption,
    string ModelUsed,
    bool UsedSymbolicFallback,
    string? ErrorMessage = null);

public interface IRecapComicService
{
    string GetComicStorageFolder();
    bool TryResolveComicFilePath(string fileName, out string fullPath);
    Task<bool> IsComicAutoGenerateEnabledAsync(CancellationToken ct = default);
    Task<string> ResolveImageModelAsync(string? overrideModel = null, CancellationToken ct = default);
    Task<ComicGenerationResult> GenerateComicForItemAsync(
        WeeklyRecapItem item,
        string? customPrompt = null,
        string? imageModelOverride = null,
        CancellationToken ct = default);
}
