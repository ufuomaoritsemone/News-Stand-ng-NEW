import { api } from "../../src/services/api";
import { escapeXml, toIso8601, xmlResponse, getSiteUrl } from "../utils/xml";

export async function loader() {
  const siteUrl = getSiteUrl();
  const entries = await api.getRecapSitemapEntries().catch(() => []);
  const nowIso = toIso8601(new Date());

  const urls = [
    {
      loc: `${siteUrl}/recap`,
      lastmod: entries[0]?.updatedAtUtc ? toIso8601(entries[0].updatedAtUtc) : nowIso,
      changefreq: "weekly",
      priority: "0.9",
    },
  ];

  for (const e of Array.isArray(entries) ? entries : []) {
    const lastmod = toIso8601(e.updatedAtUtc || e.publishedAtUtc || nowIso);
    urls.push({
      loc: `${siteUrl}/recap/${e.slug}`,
      lastmod,
      changefreq: "monthly",
      priority: "0.85",
    });

    for (const storySlug of Array.isArray(e.storySlugs) ? e.storySlugs : []) {
      urls.push({
        loc: `${siteUrl}/recap/${e.slug}/${storySlug}`,
        lastmod,
        changefreq: "monthly",
        priority: "0.8",
      });
    }
  }

  const xml = `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
${urls
  .map(
    (u) => `  <url>
    <loc>${escapeXml(u.loc)}</loc>
    <lastmod>${escapeXml(u.lastmod)}</lastmod>
    <changefreq>${u.changefreq}</changefreq>
    <priority>${u.priority}</priority>
  </url>`
  )
  .join("\n")}
</urlset>`;

  return xmlResponse(xml, 300);
}
