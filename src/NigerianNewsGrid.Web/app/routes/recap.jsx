import React from "react";
import { useLoaderData } from "react-router";
import { api } from "../../src/services/api";
import RecapEditionView from "../../src/components/RecapEditionView";
import { DEFAULT_OG_IMAGE, ORGANIZATION_ID, safeJsonLd, toAbsoluteImageUrl } from "../utils/seo";

export function meta({ data }) {
  const recap = data?.recap;
  // Distinct evergreen Hub metadata so /recap never cannibalizes /recap/{latest-slug}
  const title = "Daily & Weekly News Recaps — Original Nigerian Analysis | News Stand NG";
  const description =
    "Explore News Stand NG's Daily (Mon–Sat) digests and Sunday flagship Weekly News Recaps: original multi-source Nigerian analysis, story arcs, cartoons, and newsmakers.";
  const canonicalUrl = "https://newsstand.ng/recap";
  const leadComic = (recap?.categories || [])
    .flatMap((c) => c.items || [])
    .find((i) => i.comicImageUrl)?.comicImageUrl;
  const imageUrl = toAbsoluteImageUrl(leadComic || recap?.thumbnailUrl) || DEFAULT_OG_IMAGE;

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
    { property: "og:image:width", content: "1200" },
    { property: "og:image:height", content: "675" },
    { property: "og:image:alt", content: "News Stand NG Daily & Weekly News Recap Editorial" },
    { name: "twitter:card", content: "summary_large_image" },
    { name: "twitter:title", content: title },
    { name: "twitter:description", content: description },
    { name: "twitter:image", content: imageUrl },
    ...(imageUrl !== DEFAULT_OG_IMAGE
      ? [{ tagName: "link", rel: "preload", as: "image", href: imageUrl, fetchpriority: "high" }]
      : []),
  ];
}

export async function loader() {
  const [recap, editionsPage] = await Promise.all([
    api.getLatestRecap().catch(() => null),
    api.getRecapEditions({ page: 1, pageSize: 20 }).catch(() => ({ editions: [] })),
  ]);

  return {
    recap,
    editions: editionsPage?.editions || [],
  };
}

export default function RecapHubPage() {
  const { recap, editions } = useLoaderData();
  const latestStories = (recap?.categories || []).flatMap((c) => c.items || []).slice(0, 12);

  const structuredData = {
    "@context": "https://schema.org",
    "@graph": [
      {
        "@type": "CollectionPage",
        "@id": "https://newsstand.ng/recap#collection",
        "url": "https://newsstand.ng/recap",
        "name": "News Stand NG Daily & Weekly News Recaps",
        "description": "Archive of original Mon–Sat Daily digests and Sunday flagship Weekly Nigerian news recaps, story arcs, editorial cartoons, and key newsmakers.",
        "inLanguage": "en-NG",
        "publisher": { "@id": ORGANIZATION_ID },
        ...(latestStories.length > 0 && recap?.slug
          ? {
              "mainEntity": {
                "@type": "ItemList",
                "name": "Latest Original News Recap Stories",
                "numberOfItems": latestStories.length,
                "itemListElement": latestStories.map((story, idx) => ({
                  "@type": "ListItem",
                  "position": idx + 1,
                  "name": story.headline,
                  "url": `https://newsstand.ng/recap/${recap.slug}/${story.slug || story.id}`,
                })),
              },
            }
          : {}),
        "hasPart": (editions || []).slice(0, 12).map((ed) => ({
          "@type": "CollectionPage",
          "name": ed.title,
          "url": `https://newsstand.ng/recap/${ed.slug}`,
          "datePublished": ed.publishedAtUtc || ed.updatedAtUtc,
        })),
      },
      {
        "@type": "BreadcrumbList",
        "itemListElement": [
          { "@type": "ListItem", "position": 1, "name": "Home", "item": "https://newsstand.ng/" },
          { "@type": "ListItem", "position": 2, "name": "News Recap", "item": "https://newsstand.ng/recap" },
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
      <RecapEditionView recap={recap} editions={editions} isHub />
    </>
  );
}
