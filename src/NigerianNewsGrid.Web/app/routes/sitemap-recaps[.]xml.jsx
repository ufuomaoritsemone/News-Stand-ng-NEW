import { api } from "../../src/services/api";
import { escapeXml, toIso8601, xmlResponse, getSiteUrl } from "../utils/xml";
import { toAbsoluteImageUrl } from "../utils/seo";

export async function loader() {
  const siteUrl = getSiteUrl();
  const entries = await api.getRecapSitemapEntries().catch(() => []);
  const nowIso = toIso8601(new Date());

  const list = Array.isArray(entries) ? entries : [];
  const urls = [
    {
      loc: `${siteUrl}/recap`,
      lastmod: list[0]?.updatedAtUtc ? toIso8601(list[0].updatedAtUtc) : nowIso,
      changefreq: "daily",
      priority: "1.0",
      image: list[0]?.thumbnailUrl
        ? {
            loc: toAbsoluteImageUrl(list[0].thumbnailUrl),
            title: list[0].title || "News Stand NG Daily & Weekly News Recap",
            caption: "Original daily and weekly Nigerian news editorial recaps and cartoons from News Stand NG",
          }
        : null,
    },
  ];

  const seenLatestCadences = new Set();
  list.forEach((e) => {
    const cadenceKey = String(e.cadence || "Weekly").toLowerCase();
    const isLatest = !seenLatestCadences.has(cadenceKey);
    seenLatestCadences.add(cadenceKey);
    const lastmod = toIso8601(e.updatedAtUtc || e.publishedAtUtc || nowIso);
    const defaultLabel = cadenceKey === "daily" ? "Daily News Recap" : "Weekly News Recap";
    const editionImage = e.thumbnailUrl
      ? {
          loc: toAbsoluteImageUrl(e.thumbnailUrl),
          title: e.title || defaultLabel,
          caption: e.title || defaultLabel,
        }
      : null;

    urls.push({
      loc: `${siteUrl}/recap/${e.slug}`,
      lastmod,
      changefreq: isLatest ? "daily" : "monthly",
      priority: isLatest ? "0.95" : "0.85",
      image: editionImage,
    });

    if (Array.isArray(e.stories) && e.stories.length > 0) {
      for (const story of e.stories) {
        if (!story?.slug) continue;
        urls.push({
          loc: `${siteUrl}/recap/${e.slug}/${story.slug}`,
          lastmod,
          changefreq: isLatest ? "daily" : "monthly",
          priority: isLatest ? "0.95" : "0.85",
          image: story.imageUrl
            ? {
                loc: toAbsoluteImageUrl(story.imageUrl),
                title: story.headline || e.title,
                caption: story.caption || story.headline || e.title,
              }
            : null,
        });
      }
    } else {
      for (const storySlug of Array.isArray(e.storySlugs) ? e.storySlugs : []) {
        urls.push({
          loc: `${siteUrl}/recap/${e.slug}/${storySlug}`,
          lastmod,
          changefreq: isLatest ? "daily" : "monthly",
          priority: isLatest ? "0.95" : "0.85",
          image: null,
        });
      }
    }
  });

  const xml = `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9"
        xmlns:image="http://www.google.com/schemas/sitemap-image/1.1">
${urls
  .map((u) => {
    const imageXml = u.image?.loc
      ? `\n    <image:image>
      <image:loc>${escapeXml(u.image.loc)}</image:loc>
      <image:title>${escapeXml(u.image.title || "News Stand NG Editorial")}</image:title>
      <image:caption>${escapeXml(u.image.caption || u.image.title || "News Stand NG Editorial")}</image:caption>
    </image:image>`
      : "";
    return `  <url>
    <loc>${escapeXml(u.loc)}</loc>
    <lastmod>${escapeXml(u.lastmod)}</lastmod>
    <changefreq>${u.changefreq}</changefreq>
    <priority>${u.priority}</priority>${imageXml}
  </url>`;
  })
  .join("\n")}
</urlset>`;

  return xmlResponse(xml, 300);
}
