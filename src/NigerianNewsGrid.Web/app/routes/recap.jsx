import React from "react";
import { useLoaderData } from "react-router";
import { api } from "../../src/services/api";
import RecapEditionView from "../../src/components/RecapEditionView";
import { DEFAULT_OG_IMAGE, toAbsoluteImageUrl } from "../utils/seo";

export function meta({ data }) {
  const recap = data?.recap;
  const title = recap?.title
    ? `${recap.title} | News Stand NG`
    : "Weekly News Recap — Nigeria's Top Story Arcs & Personalities | News Stand NG";
  const description =
    recap?.metaDescription ||
    "Original weekly editorial synthesis of Nigeria's top stories across Politics, Business, Entertainment, and International news, tracing 14-day story arcs and prominent personalities.";
  const canonicalUrl = "https://newsstand.ng/recap";
  const imageUrl = toAbsoluteImageUrl(recap?.thumbnailUrl) || DEFAULT_OG_IMAGE;

  return [
    { title },
    { name: "description", content: description },
    { tagName: "link", rel: "canonical", href: canonicalUrl },
    { name: "robots", content: "index, follow, max-image-preview:large, max-snippet:-1, max-video-preview:-1" },
    { property: "og:type", content: "website" },
    { property: "og:site_name", content: "News Stand NG" },
    { property: "og:title", content: title },
    { property: "og:description", content: description },
    { property: "og:url", content: canonicalUrl },
    { property: "og:image", content: imageUrl },
    { name: "twitter:card", content: "summary_large_image" },
    { name: "twitter:title", content: title },
    { name: "twitter:description", content: description },
    { name: "twitter:image", content: imageUrl },
  ];
}

export async function loader() {
  const [recap, editionsPage] = await Promise.all([
    api.getLatestRecap().catch(() => null),
    api.getRecapEditions({ page: 1, pageSize: 12 }).catch(() => ({ editions: [] })),
  ]);

  return {
    recap,
    editions: editionsPage?.editions || [],
  };
}

export default function RecapHubPage() {
  const { recap, editions } = useLoaderData();

  const structuredData = {
    "@context": "https://schema.org",
    "@graph": [
      {
        "@type": "CollectionPage",
        "@id": "https://newsstand.ng/recap#collection",
        "url": "https://newsstand.ng/recap",
        "name": "News Stand NG Weekly News Recap",
        "description": "Archive of original weekly Nigerian news recaps, 14-day story arcs, and prominent personality spotlights.",
        "publisher": {
          "@type": "NewsMediaOrganization",
          "name": "News Stand NG",
          "url": "https://newsstand.ng"
        },
        "hasPart": (editions || []).slice(0, 10).map((ed) => ({
          "@type": "AnalysisNewsArticle",
          "headline": ed.title,
          "url": `https://newsstand.ng/recap/${ed.slug}`,
          "datePublished": ed.publishedAtUtc || ed.updatedAtUtc
        }))
      },
      {
        "@type": "BreadcrumbList",
        "itemListElement": [
          { "@type": "ListItem", "position": 1, "name": "Home", "item": "https://newsstand.ng" },
          { "@type": "ListItem", "position": 2, "name": "News Recap", "item": "https://newsstand.ng/recap" }
        ]
      }
    ]
  };

  return (
    <>
      <script
        type="application/ld+json"
        dangerouslySetInnerHTML={{ __html: JSON.stringify(structuredData) }}
      />
      <RecapEditionView recap={recap} editions={editions} isHub />
    </>
  );
}
