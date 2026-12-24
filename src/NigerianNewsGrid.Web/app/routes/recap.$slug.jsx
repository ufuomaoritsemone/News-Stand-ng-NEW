import React from "react";
import { useLoaderData } from "react-router";
import { api } from "../../src/services/api";
import RecapEditionView from "../../src/components/RecapEditionView";
import {
  DEFAULT_OG_IMAGE,
  ORGANIZATION_ID,
  buildSeoTitle,
  safeJsonLd,
  toAbsoluteImageUrl,
  truncateAtWordBoundary,
} from "../utils/seo";

export function meta({ data }) {
  const recap = data?.recap;
  if (!recap) {
    return [
      { title: "News Recap Not Found | News Stand NG" },
      { name: "robots", content: "noindex, nofollow" },
    ];
  }

  const isDaily = String(recap.cadence || "").toLowerCase() === "daily";
  const title = buildSeoTitle(recap.title);
  const description = truncateAtWordBoundary(
    recap.metaDescription ||
      recap.editorialIntro ||
      (isDaily
        ? "Original daily Nigerian news digest from News Stand NG Editorial Desk."
        : "Original weekly Nigerian news synthesis from News Stand NG Editorial Desk."),
    155
  );
  const canonicalUrl = `https://newsstand.ng/recap/${recap.slug}`;
  const leadComic = (recap.categories || []).flatMap((c) => c.items || []).find((i) => i.comicImageUrl)?.comicImageUrl;
  const imageUrl = toAbsoluteImageUrl(leadComic || recap.thumbnailUrl) || DEFAULT_OG_IMAGE;

  return [
    { title },
    { name: "description", content: description },
    { tagName: "link", rel: "canonical", href: canonicalUrl },
    { name: "robots", content: "index, follow, max-image-preview:large, max-snippet:-1, max-video-preview:-1" },
    { property: "og:type", content: "website" },
    { property: "og:site_name", content: "News Stand NG" },
    { property: "og:title", content: recap.title },
    { property: "og:description", content: description },
    { property: "og:url", content: canonicalUrl },
    { property: "og:image", content: imageUrl },
    { property: "og:image:width", content: "1200" },
    { property: "og:image:height", content: "675" },
    { property: "og:image:alt", content: recap.title },
    { property: "article:published_time", content: recap.publishedAtUtc || recap.generatedAtUtc },
    { property: "article:modified_time", content: recap.updatedAtUtc || recap.publishedAtUtc },
    { name: "twitter:card", content: "summary_large_image" },
    { name: "twitter:title", content: recap.title },
    { name: "twitter:description", content: description },
    { name: "twitter:image", content: imageUrl },
    ...(imageUrl !== DEFAULT_OG_IMAGE
      ? [{ tagName: "link", rel: "preload", as: "image", href: imageUrl, fetchpriority: "high" }]
      : []),
  ];
}

export async function loader({ params }) {
  const { slug } = params;
  if (!slug) {
    throw new Response("Recap slug is required", { status: 400 });
  }

  const [recap, editionsPage] = await Promise.all([
    api.getRecapBySlug(slug).catch(() => null),
    api.getRecapEditions({ page: 1, pageSize: 16 }).catch(() => ({ editions: [] })),
  ]);

  if (!recap) {
    throw new Response("News Recap Not Found", { status: 404 });
  }

  return {
    recap,
    editions: editionsPage?.editions || [],
  };
}

export default function RecapSlugPage() {
  const { recap, editions } = useLoaderData();
  const canonicalUrl = `https://newsstand.ng/recap/${recap.slug}`;
  const allItems = (recap.categories || []).flatMap((c) => c.items || []);
  const leadComic = allItems.find((i) => i.comicImageUrl)?.comicImageUrl;
  const imageUrl = toAbsoluteImageUrl(leadComic || recap.thumbnailUrl) || DEFAULT_OG_IMAGE;

  const isEditorialDesk =
    !recap.authorName ||
    recap.authorName.toLowerCase().includes("editorial desk") ||
    recap.isAutoPublished;

  const authorSchema = isEditorialDesk
    ? {
        "@type": "Organization",
        "name": recap.authorName || "News Stand NG Editorial Desk",
        "url": "https://newsstand.ng/editorial-policy",
      }
    : {
        "@type": "Person",
        "name": recap.authorName,
        ...(recap.authorRole ? { "jobTitle": recap.authorRole } : {}),
      };

  const isDaily = String(recap.cadence || "").toLowerCase() === "daily";
  const itemListSchema =
    allItems.length > 0
      ? {
          "@type": "ItemList",
          "name": `${recap.title} — Original ${isDaily ? "Daily" : "Weekly"} Stories`,
          "numberOfItems": allItems.length,
          "itemListElement": allItems.map((item, idx) => ({
            "@type": "ListItem",
            "position": idx + 1,
            "name": item.headline,
            "url": `${canonicalUrl}/${item.slug || item.id}`,
          })),
        }
      : undefined;

  // Edition page serves as a CollectionPage indexing standalone AnalysisNewsArticle stories
  // so it reinforces (rather than cannibalizes) each /recap/{slug}/{storySlug} URL.
  const structuredData = {
    "@context": "https://schema.org",
    "@graph": [
      {
        "@type": "CollectionPage",
        "@id": `${canonicalUrl}#edition`,
        "url": canonicalUrl,
        "name": recap.title,
        "description": recap.metaDescription || recap.editorialIntro,
        "inLanguage": "en-NG",
        "image": [imageUrl],
        "datePublished": recap.publishedAtUtc || recap.generatedAtUtc,
        "dateModified": recap.updatedAtUtc || recap.publishedAtUtc || recap.generatedAtUtc,
        "author": authorSchema,
        "publisher": { "@id": ORGANIZATION_ID },
        ...(itemListSchema ? { "mainEntity": itemListSchema } : {}),
        "hasPart": allItems.map((item) => ({
          "@type": "AnalysisNewsArticle",
          "headline": item.headline,
          "url": `${canonicalUrl}/${item.slug || item.id}`,
          "articleSection": item.category,
          "datePublished": recap.publishedAtUtc || item.publishedAtUtc,
        })),
      },
      {
        "@type": "BreadcrumbList",
        "itemListElement": [
          { "@type": "ListItem", "position": 1, "name": "Home", "item": "https://newsstand.ng/" },
          { "@type": "ListItem", "position": 2, "name": "News Recap", "item": "https://newsstand.ng/recap" },
          { "@type": "ListItem", "position": 3, "name": recap.title, "item": canonicalUrl },
        ],
      },
    ],
  };

  return (
    <>
      <script
        type="application/ld+json"
        dangerouslySetInnerHTML={{ __html: safeJsonLd(structuredData) }}
      />
      <RecapEditionView recap={recap} editions={editions} />
    </>
  );
}
