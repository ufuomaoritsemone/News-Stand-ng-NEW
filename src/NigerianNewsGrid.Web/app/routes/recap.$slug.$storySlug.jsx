import React from "react";
import { useLoaderData, Link } from "react-router";
import { api, getOptimizedImageUrl } from "../../src/services/api";
import Footer from "../../src/components/Footer";
import {
  DEFAULT_OG_IMAGE,
  ORGANIZATION_ID,
  buildSeoTitle,
  safeJsonLd,
  toAbsoluteImageUrl,
  truncateAtWordBoundary,
} from "../utils/seo";
import {
  ArrowLeft,
  ArrowRight,
  Calendar,
  Clock,
  Layers,
  ExternalLink,
  ShieldCheck,
  UserCheck,
  Sparkles,
  Tag,
} from "lucide-react";

function formatWatDate(iso) {
  if (!iso) return "";
  try {
    return new Date(iso).toLocaleDateString("en-NG", {
      month: "short",
      day: "numeric",
      year: "numeric",
      timeZone: "Africa/Lagos",
    });
  } catch {
    return "";
  }
}

/**
 * Splits magazine narrative body into structured blocks supporting Markdown `##` / `###` subheadings
 * while staying 100% backwards-compatible with plain multi-paragraph text.
 */
function parseStoryBlocks(bodyText) {
  return (bodyText || "")
    .split(/\n{2,}/)
    .map((chunk) => chunk.trim())
    .filter(Boolean)
    .map((chunk) => {
      if (chunk.startsWith("### ")) {
        return { type: "h3", text: chunk.slice(4).trim() };
      }
      if (chunk.startsWith("## ")) {
        return { type: "h2", text: chunk.slice(3).trim() };
      }
      return { type: "p", text: chunk };
    });
}

export function meta({ data }) {
  if (!data?.detail?.story) {
    return [
      { title: "Recap Story Not Found | News Stand NG" },
      { name: "robots", content: "noindex, nofollow" },
    ];
  }

  const { detail } = data;
  const { story } = detail;
  const title = buildSeoTitle(story.headline);
  const description = truncateAtWordBoundary(story.recapSummary || story.storyBody || "", 155);
  const canonicalUrl = `https://newsstand.ng/recap/${detail.editionSlug}/${story.slug}`;
  const imageUrl = toAbsoluteImageUrl(story.comicImageUrl || story.imageUrl) || DEFAULT_OG_IMAGE;
  const keywords = Array.isArray(story.keywords) ? story.keywords.filter(Boolean) : [];

  return [
    { title },
    { name: "description", content: description },
    { tagName: "link", rel: "canonical", href: canonicalUrl },
    { name: "robots", content: "index, follow, max-image-preview:large, max-snippet:-1, max-video-preview:-1" },
    { property: "og:type", content: "article" },
    { property: "og:site_name", content: "News Stand NG" },
    { property: "og:title", content: story.headline },
    { property: "og:description", content: description },
    { property: "og:url", content: canonicalUrl },
    { property: "og:image", content: imageUrl },
    { property: "og:image:secure_url", content: imageUrl },
    { property: "og:image:width", content: "1200" },
    { property: "og:image:height", content: "675" },
    { property: "og:image:alt", content: story.comicCaption || story.headline },
    { property: "article:published_time", content: detail.editionPublishedAtUtc || story.publishedAtUtc },
    { property: "article:modified_time", content: detail.editionUpdatedAtUtc || story.publishedAtUtc },
    { property: "article:section", content: story.category },
    ...keywords.slice(0, 6).map((kw) => ({ property: "article:tag", content: kw })),
    { name: "twitter:card", content: "summary_large_image" },
    { name: "twitter:title", content: story.headline },
    { name: "twitter:description", content: description },
    { name: "twitter:image", content: imageUrl },
    ...(imageUrl !== DEFAULT_OG_IMAGE
      ? [{ tagName: "link", rel: "preload", as: "image", href: imageUrl, fetchpriority: "high" }]
      : []),
  ];
}

export async function loader({ params }) {
  const { slug, storySlug } = params;
  if (!slug || !storySlug) {
    throw new Response("Recap story parameters required", { status: 400 });
  }

  const detail = await api.getRecapStoryBySlug(slug, storySlug).catch(() => null);
  if (!detail?.story) {
    throw new Response("Recap Story Not Found", { status: 404 });
  }

  return { detail };
}

export default function RecapStoryPage() {
  const { detail } = useLoaderData();
  const { story, previousStory, nextStory, relatedTopics = [] } = detail;
  const isDaily = String(detail.cadence || "").toLowerCase() === "daily";
  const canonicalUrl = `https://newsstand.ng/recap/${detail.editionSlug}/${story.slug}`;
  const editionUrl = `https://newsstand.ng/recap/${detail.editionSlug}`;
  const heroImageSrc = story.comicImageUrl
    ? story.comicImageUrl
    : (story.imageUrl ? getOptimizedImageUrl(story.imageUrl, 1200) : null);
  const imageUrl = toAbsoluteImageUrl(story.comicImageUrl || story.imageUrl) || DEFAULT_OG_IMAGE;

  const rawBody = story.storyBody || story.recapSummary || "";
  const blocks = parseStoryBlocks(rawBody);
  const plainBody = rawBody.replace(/^#{1,6}\s+/gm, "").replace(/\s+/g, " ").trim();
  const wordCount = plainBody ? plainBody.split(/\s+/).length : 0;
  const readMinutes = Math.max(2, Math.round(wordCount / 200));

  const isEditorialDesk =
    !detail.authorName ||
    detail.authorName.toLowerCase().includes("editorial desk") ||
    detail.isAutoPublished;

  const authorSchema = isEditorialDesk
    ? {
        "@type": "Organization",
        "name": detail.authorName || "News Stand NG Editorial Desk",
        "url": "https://newsstand.ng/editorial-policy",
      }
    : {
        "@type": "Person",
        "name": detail.authorName,
        ...(detail.authorRole ? { "jobTitle": detail.authorRole } : {}),
        "url": "https://newsstand.ng/about",
      };

  const keywordsList = Array.isArray(story.keywords) ? story.keywords.filter(Boolean) : [];
  const structuredData = {
    "@context": "https://schema.org",
    "@graph": [
      {
        "@type": "AnalysisNewsArticle",
        "@id": `${canonicalUrl}#article`,
        "mainEntityOfPage": { "@type": "WebPage", "@id": canonicalUrl },
        "isPartOf": {
          "@type": "CollectionPage",
          "@id": `${editionUrl}#edition`,
          "name": detail.editionTitle,
          "url": editionUrl,
        },
        "headline": story.headline,
        "description": truncateAtWordBoundary(story.recapSummary || plainBody, 160),
        "articleBody": plainBody,
        "wordCount": wordCount,
        "inLanguage": "en-NG",
        "isAccessibleForFree": true,
        "articleSection": story.category,
        "keywords": keywordsList.length > 0 ? keywordsList.join(", ") : story.category,
        ...(keywordsList.length > 0
          ? {
              "about": keywordsList.slice(0, 6).map((kw) => ({
                "@type": "Thing",
                "name": kw,
              })),
            }
          : {}),
        "speakable": {
          "@type": "SpeakableSpecification",
          "cssSelector": [".recap-story-headline", ".recap-story-lead"],
        },
        "image": [
          {
            "@type": "ImageObject",
            "url": imageUrl,
            "width": 1200,
            "height": 675,
            ...(story.comicCaption ? { "caption": story.comicCaption } : {}),
            ...(story.comicImageUrl
              ? {
                  "creator": { "@id": ORGANIZATION_ID },
                  "creditText": "News Stand NG Editorial Cartoon",
                  "copyrightNotice": "© News Stand NG",
                }
              : {}),
          },
        ],
        "datePublished": detail.editionPublishedAtUtc || story.publishedAtUtc,
        "dateModified": detail.editionUpdatedAtUtc || story.publishedAtUtc,
        "author": authorSchema,
        "publisher": { "@id": ORGANIZATION_ID },
        ...(story.storyClusterSlug
          ? { "isBasedOn": `https://newsstand.ng/story/${story.storyClusterSlug}` }
          : {}),
      },
      {
        "@type": "BreadcrumbList",
        "itemListElement": [
          { "@type": "ListItem", "position": 1, "name": "Home", "item": "https://newsstand.ng/" },
          { "@type": "ListItem", "position": 2, "name": "News Recap", "item": "https://newsstand.ng/recap" },
          { "@type": "ListItem", "position": 3, "name": detail.editionTitle, "item": editionUrl },
          { "@type": "ListItem", "position": 4, "name": story.headline, "item": canonicalUrl },
        ],
      },
    ],
  };

  let seenFirstParagraph = false;

  return (
    <div style={{ minHeight: "100vh" }}>
      <script
        type="application/ld+json"
        dangerouslySetInnerHTML={{ __html: safeJsonLd(structuredData) }}
      />

      {/* Consistent Site Masthead Header */}
      <header className="article-page-header">
        <div className="article-header-container">
          <Link to={`/recap/${detail.editionSlug}`} className="article-header-back-btn" title={`Back to ${isDaily ? "Daily" : "Weekly"} Recap Edition`}>
            <ArrowLeft size={18} />
            <span>{detail.editionWeekKey} Recap</span>
          </Link>

          <Link to="/" className="article-header-brand">
            <span className="brand-dot" />
            <span className="brand-title">News Stand NG</span>
          </Link>

          <Link
            to="/recap"
            style={{ fontSize: "0.84rem", fontWeight: 700, color: "var(--accent-primary, #e11d48)", textDecoration: "none" }}
          >
            All Recaps
          </Link>
        </div>
      </header>

      <main className="app-container" style={{ maxWidth: "820px", margin: "0 auto", padding: "1.5rem 1rem 3rem" }}>
        {/* Breadcrumb */}
        <nav aria-label="Breadcrumb" style={{ display: "flex", flexWrap: "wrap", alignItems: "center", gap: "0.45rem", fontSize: "0.84rem", marginBottom: "1.25rem", color: "var(--text-muted, #9ca3af)" }}>
          <Link to="/" style={{ color: "inherit", textDecoration: "none" }}>Home</Link>
          <span>/</span>
          <Link to="/recap" style={{ color: "inherit", textDecoration: "none" }}>News Recap</Link>
          <span>/</span>
          <Link to={`/recap/${detail.editionSlug}`} style={{ color: "inherit", textDecoration: "none" }}>{detail.editionWeekKey}</Link>
          <span>/</span>
          <Link to={`/category/${encodeURIComponent((story.category || "general").toLowerCase())}`} style={{ color: "var(--text-primary, inherit)", textDecoration: "none" }}>
            {story.category}
          </Link>
        </nav>

        <article>
          <header style={{ marginBottom: "1.5rem" }}>
            <div style={{ display: "flex", flexWrap: "wrap", alignItems: "center", gap: "0.55rem", marginBottom: "0.6rem", fontSize: "0.8rem", fontWeight: 700 }}>
              <span style={{ display: "inline-flex", alignItems: "center", gap: "0.3rem", textTransform: "uppercase", color: "var(--accent-primary, #e11d48)" }}>
                <Sparkles size={13} /> {story.category} · Original {isDaily ? "Daily" : "Weekly"} Recap
              </span>
              {story.isMultiWeekThread && (
                <span style={{ display: "inline-flex", alignItems: "center", gap: "0.25rem", padding: "0.15rem 0.6rem", borderRadius: "999px", background: "rgba(245, 158, 11, 0.16)", color: "#f59e0b" }}>
                  <Clock size={12} /> {isDaily ? "Continuing Thread" : "2-Week Thread"}
                </span>
              )}
              <span style={{ color: "var(--text-muted, #9ca3af)", fontWeight: 500 }}>
                <Layers size={12} style={{ verticalAlign: "middle" }} /> {story.sourceCount} {story.sourceCount === 1 ? "outlet" : "outlets"} · {readMinutes} min read
              </span>
            </div>

            <h1 className="recap-story-headline" style={{ margin: "0 0 0.75rem", fontSize: "clamp(1.65rem, 3.2vw, 2.3rem)", lineHeight: 1.22 }}>
              {story.headline}
            </h1>

            {story.recapSummary && (
              <p className="recap-story-lead" style={{ margin: "0 0 1rem", fontSize: "1.08rem", lineHeight: 1.55, color: "var(--text-secondary, #cbd5e1)" }}>
                {story.recapSummary}
              </p>
            )}

            <div style={{ display: "flex", flexWrap: "wrap", alignItems: "center", gap: "1rem", fontSize: "0.85rem", color: "var(--text-muted, #9ca3af)", paddingBottom: "1rem", borderBottom: "1px solid var(--border-color, rgba(255,255,255,0.1))" }}>
              <span style={{ display: "inline-flex", alignItems: "center", gap: "0.35rem", color: "var(--text-primary, inherit)", fontWeight: 600 }}>
                <UserCheck size={15} />
                By {detail.authorName || "News Stand NG Editorial Desk"}
                {detail.authorRole ? ` · ${detail.authorRole}` : ""}
              </span>
              <span style={{ display: "inline-flex", alignItems: "center", gap: "0.35rem" }}>
                <Calendar size={14} /> {formatWatDate(detail.editionPublishedAtUtc || story.publishedAtUtc)}
              </span>
              <Link to="/ai-disclosure" style={{ display: "inline-flex", alignItems: "center", gap: "0.3rem", color: "inherit", textDecoration: "underline" }}>
                <ShieldCheck size={14} /> Editorial &amp; AI Transparency
              </Link>
            </div>
          </header>

          {/* Primary Newspaper Editorial Comic Hero */}
          {heroImageSrc && (
            <figure
              style={{
                margin: "0 0 1.6rem",
                borderRadius: "14px",
                overflow: "hidden",
                border: "1px solid var(--border-color, rgba(255,255,255,0.14))",
                background: "#0f172a",
              }}
            >
              <img
                src={heroImageSrc}
                alt={story.comicCaption || `Editorial cartoon illustrating ${story.headline}`}
                width="1200"
                height="675"
                loading="eager"
                fetchPriority="high"
                decoding="async"
                style={{
                  width: "100%",
                  height: "auto",
                  aspectRatio: "16 / 9",
                  objectFit: "cover",
                  display: "block",
                }}
              />
              {story.comicCaption && (
                <figcaption
                  style={{
                    padding: "0.7rem 1rem",
                    fontSize: "0.86rem",
                    fontStyle: "italic",
                    color: "var(--text-muted, #9ca3af)",
                    borderTop: "1px solid var(--border-color, rgba(255,255,255,0.08))",
                  }}
                >
                  {story.comicCaption} — <strong>News Stand NG Editorial Cartoon</strong>
                </figcaption>
              )}
            </figure>
          )}

          {/* Multi-paragraph Magazine Storytelling Body with Semantic Subheadings */}
          <section aria-label="Story Narrative" style={{ fontSize: "1.06rem", lineHeight: 1.82, marginBottom: "1.75rem" }}>
            {blocks.map((block, i) => {
              if (block.type === "h2") {
                return (
                  <h2 key={i} style={{ margin: "1.65rem 0 0.65rem", fontSize: "1.3rem", lineHeight: 1.3 }}>
                    {block.text}
                  </h2>
                );
              }
              if (block.type === "h3") {
                return (
                  <h3 key={i} style={{ margin: "1.35rem 0 0.5rem", fontSize: "1.12rem", lineHeight: 1.35 }}>
                    {block.text}
                  </h3>
                );
              }
              const isLead = !seenFirstParagraph && !story.recapSummary;
              seenFirstParagraph = true;
              return (
                <p key={i} className={isLead ? "recap-story-lead" : undefined} style={{ margin: "0 0 1.15rem" }}>
                  {block.text}
                </p>
              );
            })}
          </section>

          {/* Story Arc Breakdown */}
          <section style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(220px, 1fr))", gap: "0.85rem", marginBottom: "1.75rem" }}>
            {story.originContext && (
              <div style={{ padding: "0.85rem", borderRadius: "10px", background: "rgba(245, 158, 11, 0.08)" }}>
                <div style={{ fontSize: "0.74rem", fontWeight: 700, textTransform: "uppercase", color: "#f59e0b", marginBottom: "0.25rem" }}>
                  How It Started
                </div>
                <p style={{ margin: 0, fontSize: "0.88rem", lineHeight: 1.55 }}>{story.originContext}</p>
              </div>
            )}
            {story.weeklyDevelopment && (
              <div style={{ padding: "0.85rem", borderRadius: "10px", background: "rgba(59, 130, 246, 0.08)" }}>
                <div style={{ fontSize: "0.74rem", fontWeight: 700, textTransform: "uppercase", color: "#3b82f6", marginBottom: "0.25rem" }}>
                  What Happened This Week
                </div>
                <p style={{ margin: 0, fontSize: "0.88rem", lineHeight: 1.55 }}>{story.weeklyDevelopment}</p>
              </div>
            )}
            {story.currentOutcome && (
              <div style={{ padding: "0.85rem", borderRadius: "10px", background: "rgba(16, 185, 129, 0.08)" }}>
                <div style={{ fontSize: "0.74rem", fontWeight: 700, textTransform: "uppercase", color: "#10b981", marginBottom: "0.25rem" }}>
                  Where It Stands
                </div>
                <p style={{ margin: 0, fontSize: "0.88rem", lineHeight: 1.55 }}>{story.currentOutcome}</p>
              </div>
            )}
          </section>

          {/* 14-Day Timeline Steps */}
          {Array.isArray(story.timelineSteps) && story.timelineSteps.length > 0 && (
            <section style={{ marginBottom: "1.75rem", padding: "1.1rem", borderRadius: "12px", border: "1px solid var(--border-color, rgba(255,255,255,0.1))" }}>
              <h2 style={{ margin: "0 0 0.75rem", fontSize: "1.05rem" }}>Reporting Timeline</h2>
              <ol style={{ margin: 0, paddingLeft: "1.2rem", display: "flex", flexDirection: "column", gap: "0.55rem" }}>
                {story.timelineSteps.map((step, idx) => (
                  <li key={idx} style={{ fontSize: "0.9rem", lineHeight: 1.5 }}>
                    <strong>{step.dateLabel}:</strong> {step.summary}
                    {step.sourceName ? <span style={{ color: "var(--text-muted, #9ca3af)" }}> ({step.sourceName})</span> : null}
                  </li>
                ))}
              </ol>
            </section>
          )}

          {/* Related Topic Hubs (Internal Semantic Linking) */}
          {Array.isArray(relatedTopics) && relatedTopics.length > 0 && (
            <section aria-label="Related Topic Hubs" style={{ marginBottom: "1.5rem" }}>
              <div style={{ display: "flex", alignItems: "center", gap: "0.4rem", fontSize: "0.82rem", fontWeight: 700, textTransform: "uppercase", color: "var(--text-muted, #9ca3af)", marginBottom: "0.55rem" }}>
                <Tag size={13} /> Related Topic Coverage
              </div>
              <div style={{ display: "flex", flexWrap: "wrap", gap: "0.5rem" }}>
                {relatedTopics.map((topic) => (
                  <Link
                    key={topic.slug}
                    to={`/topic/${topic.slug}`}
                    style={{
                      padding: "0.3rem 0.75rem",
                      borderRadius: "999px",
                      border: "1px solid var(--border-color, rgba(255,255,255,0.14))",
                      fontSize: "0.82rem",
                      textDecoration: "none",
                      color: "inherit",
                    }}
                  >
                    {topic.name}
                  </Link>
                ))}
              </div>
            </section>
          )}

          {/* Source & Edition Links */}
          <div style={{ display: "flex", flexWrap: "wrap", gap: "1rem", marginBottom: "2rem", fontSize: "0.88rem" }}>
            <Link to={`/recap/${detail.editionSlug}`} style={{ display: "inline-flex", alignItems: "center", gap: "0.35rem", fontWeight: 600 }}>
              <ArrowLeft size={14} /> Full {detail.editionWeekKey} Weekly Recap
            </Link>
            {story.storyClusterSlug && (
              <Link to={`/story/${story.storyClusterSlug}`} style={{ display: "inline-flex", alignItems: "center", gap: "0.35rem", fontWeight: 600 }}>
                Explore multi-source coverage <ExternalLink size={13} />
              </Link>
            )}
            {story.leadArticleSlug && (
              <Link to={`/news/${story.leadArticleSlug}`} style={{ display: "inline-flex", alignItems: "center", gap: "0.35rem", color: "var(--text-muted, #9ca3af)" }}>
                Lead report summary <ExternalLink size={13} />
              </Link>
            )}
          </div>

          {/* Previous / Next Story Navigation */}
          {(previousStory || nextStory) && (
            <nav
              aria-label="Adjacent Recap Stories"
              style={{
                display: "grid",
                gridTemplateColumns: "repeat(auto-fit, minmax(240px, 1fr))",
                gap: "1rem",
                paddingTop: "1.25rem",
                borderTop: "1px solid var(--border-color, rgba(255,255,255,0.1))",
              }}
            >
              <div>
                {previousStory && (
                  <Link to={`/recap/${detail.editionSlug}/${previousStory.slug}`} style={{ textDecoration: "none", color: "inherit", display: "block" }}>
                    <div style={{ fontSize: "0.75rem", color: "var(--text-muted, #9ca3af)", marginBottom: "0.2rem" }}>
                      <ArrowLeft size={12} style={{ verticalAlign: "middle" }} /> Previous in {previousStory.category}
                    </div>
                    <div style={{ fontWeight: 600, fontSize: "0.92rem" }}>{previousStory.headline}</div>
                  </Link>
                )}
              </div>
              <div style={{ textAlign: "right" }}>
                {nextStory && (
                  <Link to={`/recap/${detail.editionSlug}/${nextStory.slug}`} style={{ textDecoration: "none", color: "inherit", display: "block" }}>
                    <div style={{ fontSize: "0.75rem", color: "var(--text-muted, #9ca3af)", marginBottom: "0.2rem" }}>
                      Next in {nextStory.category} <ArrowRight size={12} style={{ verticalAlign: "middle" }} />
                    </div>
                    <div style={{ fontWeight: 600, fontSize: "0.92rem" }}>{nextStory.headline}</div>
                  </Link>
                )}
              </div>
            </nav>
          )}
        </article>
      </main>
      <Footer />
    </div>
  );
}
