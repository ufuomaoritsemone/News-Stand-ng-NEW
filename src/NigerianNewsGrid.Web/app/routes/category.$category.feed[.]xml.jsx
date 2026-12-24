import { api } from "../../src/services/api";
import { escapeXml, xmlResponse, getSiteUrl } from "../utils/xml";
import { toAbsoluteImageUrl } from "../utils/seo";

export async function loader({ params }) {
  const categoryParam = params.category || "general";
  const siteUrl = getSiteUrl();

  const formattedCategory =
    categoryParam.charAt(0).toUpperCase() + categoryParam.slice(1).toLowerCase();

  let articles = [];
  let categoryRecap = null;
  try {
    const [data, recap] = await Promise.all([
      api.getArticles({
        category: categoryParam,
        pageSize: 50,
      }).catch(() => []),
      api.getLatestRecap({ category: formattedCategory }).catch(() => null),
    ]);
    articles = Array.isArray(data) ? data : data?.items || [];
    categoryRecap = recap?.slug ? recap : null;
  } catch (err) {
    console.warn(`[Category RSS Feed] Failed for ${categoryParam}:`, err.message);
  }

  const nowRfc822 = new Date().toUTCString();
  const feedUrl = `${siteUrl}/category/${categoryParam}/feed.xml`;
  const categoryPageUrl = `${siteUrl}/category/${categoryParam}`;

  const recapStories = categoryRecap
    ? (categoryRecap.categories || []).flatMap((g) => g.items || [])
    : [];

  const recapItemsXml = recapStories
    .map((story) => {
      const storySlug = story.slug || story.id;
      const itemUrl = `${siteUrl}/recap/${categoryRecap.slug}/${storySlug}`;
      const pubDate = (categoryRecap.publishedAtUtc || story.publishedAtUtc)
        ? new Date(categoryRecap.publishedAtUtc || story.publishedAtUtc).toUTCString()
        : nowRfc822;
      const mediaUrl = (story.comicImageUrl || story.imageUrl)
        ? toAbsoluteImageUrl(story.comicImageUrl || story.imageUrl)
        : null;
      const mediaXml = mediaUrl
        ? `\n      <media:content url="${escapeXml(mediaUrl)}" medium="image" width="1200" height="675" />`
        : "";

      return `    <item>
      <title>${escapeXml(story.headline || `${formattedCategory} Weekly Recap`)}</title>
      <link>${escapeXml(itemUrl)}</link>
      <guid isPermaLink="true">${escapeXml(itemUrl)}</guid>
      <pubDate>${escapeXml(pubDate)}</pubDate>
      <description>${escapeXml(story.recapSummary || `Original ${formattedCategory} analysis on News Stand NG.`)}</description>
      <category>Weekly Recap</category>
      <category>${escapeXml(formattedCategory)}</category>${mediaXml}
    </item>`;
    })
    .join("\n");

  const xml = `<?xml version="1.0" encoding="UTF-8"?>
<rss version="2.0" xmlns:atom="http://www.w3.org/2005/Atom" xmlns:media="http://search.yahoo.com/mrss/">
  <channel>
    <title>News Stand NG — ${escapeXml(formattedCategory)} Recaps &amp; Headlines</title>
    <link>${escapeXml(categoryPageUrl)}</link>
    <description>Original ${escapeXml(formattedCategory)} weekly recaps, curated Nigerian news aggregation, and breaking coverage.</description>
    <language>en-ng</language>
    <lastBuildDate>${escapeXml(nowRfc822)}</lastBuildDate>
    <atom:link href="${escapeXml(feedUrl)}" rel="self" type="application/rss+xml" />
${recapItemsXml}
${articles
  .slice(0, 50)
  .map((a) => {
    const slug = a.slug || a.id;
    const itemUrl = `${siteUrl}/news/${slug}`;
    const pubDate = a.publishedAt ? new Date(a.publishedAt).toUTCString() : nowRfc822;
    const title = a.title || "News Story";
    const description = a.excerpt || a.summary || `Read the latest ${formattedCategory} update on News Stand NG.`;
    const category = a.category || formattedCategory;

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
