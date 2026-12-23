import React from "react";
import { useLoaderData } from "react-router";
import { api } from "../../src/services/api";
import RecapEditionView from "../../src/components/RecapEditionView";
import { DEFAULT_OG_IMAGE, toAbsoluteImageUrl } from "../utils/seo";

export function meta({ data }) {
  const recap = data?.recap;
  if (!recap) {
    return [
      { title: "Weekly Recap Not Found | News Stand NG" },
      { name: "robots", content: "noindex, nofollow" },
    ];
  }

  const title = `${recap.title} | News Stand NG`;
  const description =
    recap.metaDescription ||
    recap.editorialIntro?.slice(0, 155) ||
    "Original weekly Nigerian news synthesis from News Stand NG Editorial Desk.";
  const canonicalUrl = `https://newsstand.ng/recap/${recap.slug}`;
  const leadComic = (recap.categories || []).flatMap((c) => c.items || []).find((i) => i.comicImageUrl)?.comicImageUrl;
  const imageUrl = toAbsoluteImageUrl(leadComic || recap.thumbnailUrl) || DEFAULT_OG_IMAGE;

  return [
    { title },
    { name: "description", content: description },
    { tagName: "link", rel: "canonical", href: canonicalUrl },
    { name: "robots", content: "index, follow, max-image-preview:large, max-snippet:-1, max-video-preview:-1" },
    { property: "og:type", content: "article" },
    { property: "og:site_name", content: "News Stand NG" },
    { property: "og:title", content: title },
    { property: "og:description", content: description },
    { property: "og:url", content: canonicalUrl },
    { property: "og:image", content: imageUrl },
    { property: "article:published_time", content: recap.publishedAtUtc || recap.generatedAtUtc },
    { property: "article:modified_time", content: recap.updatedAtUtc || recap.publishedAtUtc },
    { name: "twitter:card", content: "summary_large_image" },
    { name: "twitter:title", content: title },
    { name: "twitter:description", content: description },
    { name: "twitter:image", content: imageUrl },
  ];
}

export async function loader({ params }) {
  const { slug } = params;
  if (!slug) {
    throw new Response("Recap slug is required", { status: 400 });
  }

  const [recap, editionsPage] = await Promise.all([
    api.getRecapBySlug(slug).catch(() => null),
    api.getRecapEditions({ page: 1, pageSize: 12 }).catch(() => ({ editions: [] })),
  ]);

  if (!recap) {
    throw new Response("Weekly Recap Not Found", { status: 404 });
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
        "url": "https://newsstand.ng/editorial-policy"
      }
    : {
        "@type": "Person",
        "name": recap.authorName,
        ...(recap.authorRole ? { "jobTitle": recap.authorRole } : {})
      };

  const structuredData = {
    "@context": "https://schema.org",
    "@graph": [
      {
        "@type": "AnalysisNewsArticle",
        "@id": `${canonicalUrl}#article`,
        "mainEntityOfPage": { "@type": "WebPage", "@id": canonicalUrl },
        "headline": recap.title,
        "description": recap.metaDescription || recap.editorialIntro,
        "image": [imageUrl],
        "datePublished": recap.publishedAtUtc || recap.generatedAtUtc,
        "dateModified": recap.updatedAtUtc || recap.publishedAtUtc || recap.generatedAtUtc,
        "author": authorSchema,
        "publisher": {
          "@type": "NewsMediaOrganization",
          "name": "News Stand NG",
          "url": "https://newsstand.ng",
          "logo": {
            "@type": "ImageObject",
            "url": "https://newsstand.ng/logo.png",
            "width": 512,
            "height": 512
          }
        },
        "isBasedOn": allItems
          .filter((i) => i.storyClusterSlug)
          .slice(0, 10)
          .map((i) => `https://newsstand.ng/story/${i.storyClusterSlug}`)
      },
      {
        "@type": "BreadcrumbList",
        "itemListElement": [
          { "@type": "ListItem", "position": 1, "name": "Home", "item": "https://newsstand.ng" },
          { "@type": "ListItem", "position": 2, "name": "News Recap", "item": "https://newsstand.ng/recap" },
          { "@type": "ListItem", "position": 3, "name": recap.title, "item": canonicalUrl }
        ]
      },
      ...(allItems.length > 0
        ? [{
            "@type": "ItemList",
            "name": `${recap.title} — Featured Story Arcs`,
            "numberOfItems": allItems.length,
            "itemListElement": allItems.map((item, idx) => ({
              "@type": "ListItem",
              "position": idx + 1,
              "name": item.headline,
              "url": `${canonicalUrl}/${item.slug || item.id}`
            }))
          }]
        : [])
    ]
  };

  return (
    <>
      <script
        type="application/ld+json"
        dangerouslySetInnerHTML={{ __html: JSON.stringify(structuredData) }}
      />
      <RecapEditionView recap={recap} editions={editions} />
    </>
  );
}
