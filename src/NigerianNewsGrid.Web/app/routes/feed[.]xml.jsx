import { api } from "../../src/services/api";
import { escapeXml, xmlResponse, getSiteUrl } from "../utils/xml";
import { toAbsoluteImageUrl } from "../utils/seo";

export async function loader() {
  const siteUrl = getSiteUrl();

  let articles = [];
  let recaps = [];
  let latestRecap = null;
  try {
    const [data, recapPage, latest] = await Promise.all([
      api.getArticles({ pageSize: 50 }).catch(() => []),
      api.getRecapEditions({ page: 1, pageSize: 5 }).catch(() => ({ editions: [] })),
      api.getLatestRecap().catch(() => null),
    ]);
    articles = Array.isArray(data) ? data : data?.items || [];
    recaps = Array.isArray(recapPage?.editions) ? recapPage.editions : [];
    latestRecap = latest?.slug ? latest : null;
  } catch (err) {
    console.warn("[RSS Feed] Failed to fetch feed items:", err.message);
  }

  const nowRfc822 = new Date().toUTCString();

  // Prioritize individual original Weekly Recap stories at the very top of the RSS feed
  const latestRecapStories = latestRecap
    ? (latestRecap.categories || []).flatMap((g) => g.items || [])
    : [];

  const latestIsDaily = String(latestRecap?.cadence || "").toLowerCase() === "daily";
  const latestRecapCategory = latestIsDaily ? "Daily Recap" : "Weekly Recap";

  const recapStoryItemsXml = latestRecapStories
    .map((story) => {
      const storySlug = story.slug || story.id;
      const itemUrl = `${siteUrl}/recap/${latestRecap.slug}/${storySlug}`;
      const pubDate = (latestRecap.publishedAtUtc || story.publishedAtUtc)
        ? new Date(latestRecap.publishedAtUtc || story.publishedAtUtc).toUTCString()
        : nowRfc822;
      const title = story.headline || `${latestRecapCategory} Story`;
      const description =
        story.recapSummary ||
        (latestIsDaily
          ? "Original daily Nigerian news digest from News Stand NG Editorial Desk."
          : "Original Nigerian news analysis and 14-day story arc from News Stand NG Editorial Desk.");
      const mediaUrl = (story.comicImageUrl || story.imageUrl)
        ? toAbsoluteImageUrl(story.comicImageUrl || story.imageUrl)
        : null;
      const mediaXml = mediaUrl
        ? `\n      <media:content url="${escapeXml(mediaUrl)}" medium="image" width="1200" height="675" />`
        : "";

      return `    <item>
      <title>${escapeXml(title)}</title>
      <link>${escapeXml(itemUrl)}</link>
      <guid isPermaLink="true">${escapeXml(itemUrl)}</guid>
      <pubDate>${escapeXml(pubDate)}</pubDate>
      <description>${escapeXml(description)}</description>
      <category>${escapeXml(latestRecapCategory)}</category>
      <category>${escapeXml(story.category || "General")}</category>${mediaXml}
    </item>`;
    })
    .join("\n");

  const recapItemsXml = recaps
    .map((r) => {
      const rIsDaily = String(r.cadence || "").toLowerCase() === "daily";
      const rCat = rIsDaily ? "Daily Recap" : "Weekly Recap";
      const itemUrl = `${siteUrl}/recap/${r.slug}`;
      const pubDate = r.publishedAtUtc ? new Date(r.publishedAtUtc).toUTCString() : nowRfc822;
      const title = r.title || (rIsDaily ? "Daily News Recap" : "Weekly News Recap");
      const description =
        r.metaDescription ||
        (rIsDaily
          ? "Original daily Nigerian news digest from News Stand NG."
          : "Original weekly Nigerian news editorial recap from News Stand NG.");
      return `    <item>
      <title>${escapeXml(title)}</title>
      <link>${escapeXml(itemUrl)}</link>
      <guid isPermaLink="true">${escapeXml(itemUrl)}</guid>
      <pubDate>${escapeXml(pubDate)}</pubDate>
      <description>${escapeXml(description)}</description>
      <category>${escapeXml(rCat)}</category>
    </item>`;
    })
    .join("\n");

  const xml = `<?xml version="1.0" encoding="UTF-8"?>
<rss version="2.0" xmlns:atom="http://www.w3.org/2005/Atom" xmlns:media="http://search.yahoo.com/mrss/">
  <channel>
    <title>News Stand NG — Daily &amp; Weekly News Recaps &amp; Latest Headlines</title>
    <link>${escapeXml(siteUrl)}</link>
    <description>Original Mon–Sat Daily digests, Sunday flagship Weekly Nigerian news analysis, editorial cartoons, and real-time breaking headlines.</description>
    <language>en-ng</language>
    <lastBuildDate>${escapeXml(nowRfc822)}</lastBuildDate>
    <atom:link href="${escapeXml(`${siteUrl}/feed.xml`)}" rel="self" type="application/rss+xml" />
${recapStoryItemsXml}
${recapItemsXml}
${articles
  .slice(0, 50)
  .map((a) => {
    const slug = a.slug || a.id;
    const itemUrl = `${siteUrl}/news/${slug}`;
    const pubDate = a.publishedAt ? new Date(a.publishedAt).toUTCString() : nowRfc822;
    const title = a.title || "News Story";
    const description = a.excerpt || a.summary || "Read the latest news update on News Stand NG.";
    const category = a.category || "General";

    return `    <item>
      <title>${escapeXml(title)}</title>
      <link>${escapeXml(itemUrl)}</link>
      <guid isPermaLink="true">${escapeXml(itemUrl)}</guid>
      <pubDate>${escapeXml(pubDate)}</pubDate>
      <description>${escapeXml(description)}</description>
      <category>${escapeXml(category)}</category>
    </item>`;
  })
  .join("\n")}
  </channel>
</rss>`;

  return xmlResponse(xml, 300);
}
