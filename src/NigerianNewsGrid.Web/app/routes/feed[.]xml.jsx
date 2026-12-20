import { api } from "../../src/services/api";
import { escapeXml, xmlResponse, getSiteUrl } from "../utils/xml";

export async function loader() {
  const siteUrl = getSiteUrl();

  let articles = [];
  let recaps = [];
  try {
    const [data, recapPage] = await Promise.all([
      api.getArticles({ pageSize: 50 }).catch(() => []),
      api.getRecapEditions({ page: 1, pageSize: 5 }).catch(() => ({ editions: [] })),
    ]);
    articles = Array.isArray(data) ? data : data?.items || [];
    recaps = Array.isArray(recapPage?.editions) ? recapPage.editions : [];
  } catch (err) {
    console.warn("[RSS Feed] Failed to fetch feed items:", err.message);
  }

  const nowRfc822 = new Date().toUTCString();

  const recapItemsXml = recaps
    .map((r) => {
      const itemUrl = `${siteUrl}/recap/${r.slug}`;
      const pubDate = r.publishedAtUtc ? new Date(r.publishedAtUtc).toUTCString() : nowRfc822;
      const title = r.title || "Weekly News Recap";
      const description = r.metaDescription || "Original weekly Nigerian news editorial recap from News Stand NG.";
      return `    <item>
      <title>${escapeXml(title)}</title>
      <link>${escapeXml(itemUrl)}</link>
      <guid isPermaLink="true">${escapeXml(itemUrl)}</guid>
      <pubDate>${escapeXml(pubDate)}</pubDate>
      <description>${escapeXml(description)}</description>
      <category>Weekly Recap</category>
    </item>`;
    })
    .join("\n");

  const xml = `<?xml version="1.0" encoding="UTF-8"?>
<rss version="2.0" xmlns:atom="http://www.w3.org/2005/Atom">
  <channel>
    <title>News Stand NG — Latest Headlines &amp; Weekly Recaps</title>
    <link>${escapeXml(siteUrl)}</link>
    <description>Curated real-time Nigerian news aggregation, breaking headlines, and original weekly editorial recaps.</description>
    <language>en-ng</language>
    <lastBuildDate>${escapeXml(nowRfc822)}</lastBuildDate>
    <atom:link href="${escapeXml(`${siteUrl}/feed.xml`)}" rel="self" type="application/rss+xml" />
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
