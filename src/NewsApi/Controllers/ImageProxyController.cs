using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NewsApi.Data;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;

namespace NewsApi.Controllers;

[ApiController]
[Route("api/v1/img")]
[Route("api/img")]
public class ImageProxyController(
    IHttpClientFactory httpClientFactory,
    IWebHostEnvironment env,
    NewsDbContext db,
    ILogger<ImageProxyController> logger) : ControllerBase
{
    private static readonly object SponsorHostCacheLock = new();
    private static HashSet<string> _cachedSponsorHosts = new(StringComparer.OrdinalIgnoreCase);
    private static DateTime _sponsorHostsCachedAtUtc = DateTime.MinValue;
    private static readonly TimeSpan SponsorHostCacheTtl = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Clears the cached sponsored image host allowlist so newly created or updated campaigns
    /// can be proxied immediately without waiting for TTL expiry.
    /// </summary>
    public static void InvalidateSponsorHostCache()
    {
        lock (SponsorHostCacheLock)
        {
            _sponsorHostsCachedAtUtc = DateTime.MinValue;
        }
    }
    private static readonly HashSet<string> AllowedDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "punchng.com",
        "vanguardngr.com",
        "premiumtimesng.com",
        "guardian.ng",
        "thenationonlineng.net",
        "dailypost.ng",
        "channelstv.com",
        "tribuneonlineng.com",
        "thecable.ng",
        "saharareporters.com",
        "businessday.ng",
        "sunnewsonline.com",
        "leadership.ng",
        "dailytrust.com",
        "thisdaylive.com",
        "peoplesdailyng.com",
        "blueprint.ng",
        "nairametrics.com",
        "technext24.com",
        "techcabal.com",
        "techpoint.africa",
        "nan.ng",
        "von.gov.ng",
        "arise.tv",
        "ariseplay.com",
        "images.unsplash.com",
        "unsplash.com",
        "cdn.punchng.com",
        "wp.com",
        "i0.wp.com",
        "ytimg.com",
        "youtube.com",
        "s.w.org",
        "cloudfront.net",
        "cloudinary.com",
        "newsstand.ng",
        "nigeriannewsgrid.com",
        "bbci.co.uk",
        "aljazeera.net",
        "reuters.com"
    };

    [HttpGet]
    [ResponseCache(Duration = 604800, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> GetOptimizedImage(
        [FromQuery] string url,
        [FromQuery] int? w = 800,
        [FromQuery] int? q = 80,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return BadRequest("Image URL is required.");
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var targetUri) ||
            (targetUri.Scheme != Uri.UriSchemeHttp && targetUri.Scheme != Uri.UriSchemeHttps))
        {
            return BadRequest("Invalid image URL scheme. Only HTTP and HTTPS are permitted.");
        }

        // SSRF Guard: Verify host is not loopback/private and matches allowed publisher or active sponsor domains
        if (!await IsAllowedHostAsync(targetUri.Host, ct))
        {
            logger.LogWarning("Blocked image proxy request to unauthorized host: {Host}", targetUri.Host);
            return StatusCode(StatusCodes.Status403Forbidden, "Target host is not permitted by proxy policy.");
        }

        var safeWidth = Math.Clamp(w ?? 800, 64, 1920);
        var safeQuality = Math.Clamp(q ?? 80, 20, 100);

        var cacheKey = ComputeHash($"{targetUri}_{safeWidth}_{safeQuality}");
        var cacheDir = Path.Combine(env.ContentRootPath, "data", "img_cache");
        Directory.CreateDirectory(cacheDir);
        var cachedFilePath = Path.Combine(cacheDir, $"{cacheKey}.webp");

        // Serve cached file if present
        if (System.IO.File.Exists(cachedFilePath))
        {
            var eTag = $"\"{cacheKey}\"";
            if (Request.Headers.TryGetValue("If-None-Match", out var clientETag) && clientETag == eTag)
            {
                return StatusCode(StatusCodes.Status304NotModified);
            }

            Response.Headers.Append("ETag", eTag);
            Response.Headers.Append("Cache-Control", "public, max-age=604800, s-maxage=2592000");
            return PhysicalFile(cachedFilePath, "image/webp");
        }

        try
        {
            var client = httpClientFactory.CreateClient("ImageProxy");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));

            var currentUri = targetUri;
            HttpResponseMessage? response = null;
            for (int redirectCount = 0; redirectCount <= 3; redirectCount++)
            {
                response = await client.GetAsync(currentUri, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location != null)
                {
                    var nextUri = response.Headers.Location.IsAbsoluteUri
                        ? response.Headers.Location
                        : new Uri(currentUri, response.Headers.Location);
                    response.Dispose();
                    response = null;

                    if ((nextUri.Scheme != Uri.UriSchemeHttp && nextUri.Scheme != Uri.UriSchemeHttps) ||
                        !await IsAllowedHostAsync(nextUri.Host, cts.Token))
                    {
                        logger.LogWarning("Blocked image proxy redirect to unauthorized host: {Host}", nextUri.Host);
                        return StatusCode(StatusCodes.Status403Forbidden, "Redirect target host is not permitted by proxy policy.");
                    }

                    currentUri = nextUri;
                    continue;
                }
                break;
            }

            if (response == null)
            {
                return StatusCode(StatusCodes.Status502BadGateway, "Too many redirects from upstream image server.");
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    logger.LogWarning("Upstream image fetch failed with status {Status} for {Url}", response.StatusCode, url);
                    return StatusCode((int)response.StatusCode, "Upstream image could not be retrieved.");
                }

                var contentType = response.Content.Headers.ContentType?.MediaType;
                if (contentType != null && !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                {
                    return BadRequest("Upstream resource is not a valid image format.");
                }

                const long maxImageBytes = 10 * 1024 * 1024; // 10 MB upper bound
                if (response.Content.Headers.ContentLength is > maxImageBytes)
                {
                    return StatusCode(StatusCodes.Status413PayloadTooLarge, "Upstream image exceeds maximum allowed size.");
                }

                await using var sourceStream = await response.Content.ReadAsStreamAsync(cts.Token);
                using var boundedStream = new MemoryStream();
                var buffer = new byte[81920];
                long totalRead = 0;
                int bytesRead;
                while ((bytesRead = await sourceStream.ReadAsync(buffer, cts.Token)) > 0)
                {
                    totalRead += bytesRead;
                    if (totalRead > maxImageBytes)
                    {
                        return StatusCode(StatusCodes.Status413PayloadTooLarge, "Upstream image exceeds maximum allowed size.");
                    }
                    boundedStream.Write(buffer, 0, bytesRead);
                }
                boundedStream.Position = 0;

                using var image = await Image.LoadAsync(boundedStream, cts.Token);

                // Resize only if original image is wider than target width
                if (image.Width > safeWidth)
                {
                    var targetHeight = (int)Math.Round((double)image.Height * safeWidth / image.Width);
                    image.Mutate(x => x.Resize(new ResizeOptions
                    {
                        Size = new Size(safeWidth, targetHeight),
                        Mode = ResizeMode.Max
                    }));
                }

                var encoder = new WebpEncoder
                {
                    Quality = safeQuality,
                    FileFormat = WebpFileFormatType.Lossy
                };

                var tempFilePath = Path.Combine(cacheDir, $"{cacheKey}.{Guid.NewGuid():N}.tmp");
                try
                {
                    await using (var fileStream = new FileStream(tempFilePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        await image.SaveAsync(fileStream, encoder, cts.Token);
                    }
                    System.IO.File.Move(tempFilePath, cachedFilePath, overwrite: true);
                }
                finally
                {
                    if (System.IO.File.Exists(tempFilePath))
                    {
                        try { System.IO.File.Delete(tempFilePath); } catch { }
                    }
                }
            }

            var fileETag = $"\"{cacheKey}\"";
            Response.Headers.Append("ETag", fileETag);
            Response.Headers.Append("Cache-Control", "public, max-age=604800, s-maxage=2592000");

            return PhysicalFile(cachedFilePath, "image/webp");
        }
        catch (OperationCanceledException)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout, "Image download timed out.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to optimize image: {Url}", url);
            return StatusCode(StatusCodes.Status502BadGateway, "Image processing failure.");
        }
    }

    private async Task<bool> IsAllowedHostAsync(string host, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;

        // Block localhost and loopbacks
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("127.0.0.1") ||
            host.Equals("::1"))
        {
            return false;
        }

        // Block private IP address ranges
        if (IPAddress.TryParse(host, out var ip))
        {
            if (ip.IsIPv4MappedToIPv6 || IPAddress.IsLoopback(ip)) return false;
            var bytes = ip.GetAddressBytes();
            if (bytes.Length == 4)
            {
                // 10.0.0.0/8
                if (bytes[0] == 10) return false;
                // 172.16.0.0/12
                if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return false;
                // 192.168.0.0/16
                if (bytes[0] == 192 && bytes[1] == 168) return false;
                // 169.254.0.0/16 (Link Local)
                if (bytes[0] == 169 && bytes[1] == 254) return false;
            }
            else
            {
                // Block IPv6 link-local (fe80::/10) and unique local (fc00::/7)
                if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || (bytes[0] & 0xFE) == 0xFC) return false;
            }
        }

        if (AllowedDomains.Any(domain => host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                                         host.EndsWith($".{domain}", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // Dynamic sponsor allowlist: permit hosts explicitly registered on sponsored articles in the DB
        var sponsorHosts = await GetSponsorHostsAsync(ct);
        return sponsorHosts.Contains(host);
    }

    private async Task<HashSet<string>> GetSponsorHostsAsync(CancellationToken ct)
    {
        lock (SponsorHostCacheLock)
        {
            if (DateTime.UtcNow - _sponsorHostsCachedAtUtc < SponsorHostCacheTtl)
            {
                return _cachedSponsorHosts;
            }
        }

        var imageUrls = await db.Articles
            .AsNoTracking()
            .Where(a => a.IsSponsored && a.ImageUrl != null && a.ImageUrl != "")
            .Select(a => a.ImageUrl!)
            .ToListAsync(ct);

        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawUrl in imageUrls)
        {
            if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
                !string.IsNullOrWhiteSpace(uri.Host))
            {
                hosts.Add(uri.Host);
            }
        }

        lock (SponsorHostCacheLock)
        {
            _cachedSponsorHosts = hosts;
            _sponsorHostsCachedAtUtc = DateTime.UtcNow;
            return _cachedSponsorHosts;
        }
    }

    private static string ComputeHash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes)[..16];
    }
}
