# Daily & Weekly News Recap — Implementation Plan

> **Status:** Implemented (Unified Daily Mon–Sat + Sunday Flagship Weekly Architecture)  
> **Scope:** `NewsApi`, `AdminDashboard`, `NigerianNewsGrid.Client`, `NigerianNewsGrid.Web`, `NigerianNewGrid` (.NET MAUI)  
> **Future Extension:** Scheduled AI Video & Audio Pipeline (`TtsWorker` / Media Worker)

---

## 1. Overview & Goals

Deliver an original, editorially reviewed **Daily & Weekly News Recap** section across both the Website and Mobile App:
- **Monday – Saturday (Daily News Recap)**: A lean, high-signal daily digest (24-hour primary window, 7-day continuity lookback, anti-repetition delta filter against the prior 2 daily editions, max 8 stories / 2 per category, up to 3 key newsmakers, 220–320 word original narratives, and `LeadOnly` default hero comic).
- **Sunday (Weekly News Recap — No Daily Recap on Sundays)**: Because Sunday news flow is slower, Sunday is reserved exclusively for News Stand NG's flagship **Weekly News Recap** synthesizing prevalent Nigerian and international stories across **Politics**, **Business**, **Entertainment**, **International**, and **Other** (14-day multi-week story arcs, 3–5 stories per core category, 5–8 prominent personalities, 450–600 word magazine features, and full newspaper editorial cartoons).

### Why This Matters for SEO
Because aggregated article pages primarily surface excerpts and single-story summaries, **Weekly News Recaps** serve as News Stand NG's flagship **original editorial analysis**—combining multi-source synthesis, 14-day story continuity, human editorial review/byline attribution (E-E-A-T), and `AnalysisNewsArticle` structured data to earn high-intent organic search and Google Discover traffic.

### Key Requirements
1. **Lean, High-Signal Editorial Format**: Focus strictly on an **Editorial Intro**, **14-Day Story Arcs** (3–5 stories per core category), and **Prominent Personalities** (5–8 people per week).
2. **Story-Arc Continuity (Up to 2-Week Lookback)**: Trace stories from the current week back up to **14 days** to identify if a thread started earlier, capturing *How It Started → What Happened This Week → Where It Stands*.
3. **Prominent Personalities Analysis**: Identify people who came up prominently during the week, explaining *what happened* and *where the story went*.
4. **Human-in-the-Loop Editorial Workflow (E-E-A-T)**: AI drafts each edition on **Sunday 6:00 PM WAT** in `PendingReview` state for editorial review and named byline attribution in `AdminDashboard`, with an automatic publish fallback at **Monday 6:00 AM WAT** (12-hour window, configurable) defaulting to `"News Stand NG Editorial Desk"`.
5. **Future-Ready AI Video & Audio Pipeline**: Persist narration-ready scripts and media fields (`AudioUrl`, `VideoUrl`, `MediaStatus`) on each weekly edition so a scheduled AI pipeline can later synthesize audio and video without API or UI breaking changes.

---

## 2. Existing Codebase Building Blocks

| Layer | Existing Components to Leverage |
| :--- | :--- |
| **Backend (`src/NewsApi`)** | `StoryClusteringService` (`StoryCluster`, `SourceCount`, `ArticleCount`), `Topic` (`TopicType.Person`, `Organization`, `Place`, `Theme`) + `ArticleTopic`, `ArticleEmbedding`, `ArticleEnrichmentService` + `ArticleEnrichment` (`FullSummary`, `TimelineFacts`, `KeyFiguresAndEntities`), `AiAuditLogger`, `BriefingService`, `AudioController`, `IIndexNowService`, `ISystemSettingsService`, `ISlugService` |
| **Admin (`src/AdminDashboard`)** | Existing Blazor/Admin editorial management UI & API-key/auth wiring |
| **Client (`src/NigerianNewsGrid.Client`)** | `NewsApiClient`, shared DTO records |
| **Website (`src/NigerianNewsGrid.Web`)** | React Router v7 SSR (`app/routes.js`, `app/routes/home.jsx`, `app/routes/story.$slug.jsx`, `app/routes/topic.$slug.jsx`, `app/routes/sitemap[.]xml.jsx`, `app/routes/feed[.]xml.jsx`), `src/App.jsx`, `Navbar.jsx`, `MobileBottomNav.jsx`, `TrendingStoriesSection.jsx`, `CategoryTabs.jsx`, `/ai-disclosure` |
| **Mobile (`NigerianNewGrid`)** | `AppShell.xaml` (4-tab bar preserved), `MainPage.xaml`, `DiscoverPage.xaml`, `StoryClusterPage.xaml`, `ArticleWebPage.xaml`, `AudioBriefingCoordinator`, `NewsPersistenceService` |
| **Workers (`src/TtsWorker`)** | `Service.cs` (scheduled WAT UTC+1 neural TTS synthesis & `/api/v1/audio/register` pattern) |

---

## 3. Core AI Recap Pipeline Design

### Stage 1: Retrieval & 14-Day Thread Matching
1. **Current Week Window (Days 0–7)**: Query `StoryCluster`s and deduplicated `Article`s grouped by core categories (`Politics`, `Business`, `Entertainment`, `International`, plus `Other`). Rank by `SourceCount`, `ArticleCount`, `UserEvents` engagement, and recency.
2. **2-Week Lookback Window (Days 7–14)**: For each top story—especially those breaking early in the week—search up to **14 days back** using `StoryCluster` continuity, `ArticleTopic` overlap, and `ArticleEmbedding` cosine similarity to detect multi-week threads.

### Stage 2: Prominent Personalities Extraction
1. Aggregate `ArticleTopic` (`TopicType.Person`, plus key `Organization`s) and `ArticleEnrichment.FullSummary.KeyFiguresAndEntities` across the 7-day window.
2. Rank personalities by unique `StoryCluster` appearances, publisher diversity, and engagement.
3. Select the top **5–8 prominent personalities** per weekly edition.

### Stage 3: AI Narrative Synthesis (with Extractive Fallback)
1. Call the LLM (matching `ArticleEnrichmentService`, logged via `AiAuditLogger`) with bounded, source-attributed context (titles, excerpts, and cluster facts only—never raw full scraped bodies) per category and per top personality to generate strict JSON output:
   - **SEO Title & Meta Description** (title ≤ 60 chars, description 120–155 chars).
   - **Editorial Intro** for the week.
   - **Per-Category Story Arcs** (3–5 stories per category): `RecapSummary`, `IsMultiWeekThread`, `ThreadStartedAtUtc`, `OriginContext`, `WeeklyDevelopment`, `CurrentOutcome`, `TimelineSteps`, and `ScriptSegment`.
   - **Personality Spotlights** (5–8 people): `RoleOrTitle`, `WhatHappened`, `WhereItWent`, and `ScriptSegment`.
   - **Full Narration Script (`ScriptText`)** for future audio/video generation.
2. **Fallback**: If the LLM is unavailable or quota-limited, deterministically synthesize from `StoryCluster.Summary` and `ArticleEnrichment` (`ExecutiveOverview`, `TimelineFacts`, `OutlookOrNextSteps`).

---

## 4. SEO, Structured Data & Indexing Architecture

1. **Keyword-Rich Canonical URLs**:
   - Archive/Hub: `https://newsstand.ng/recap`
   - Edition Page: `https://newsstand.ng/recap/{slug}` using human-readable date slugs, e.g., `/recap/nigeria-news-recap-dec-7-13-2026` (strictly `^[a-z0-9-]+$`, immutable once published). Store `WeekKey` (e.g., `2026-W50`) as a unique index for deduplication and week-based lookups.
2. **Structured Data (JSON-LD)**:
   - `AnalysisNewsArticle` on `/recap/{slug}` with `headline`, `description`, `datePublished`, `dateModified`, `author` (`Person` when reviewed by a named editor, or `Organization` `"News Stand NG Editorial Desk"` on auto-publish), `publisher` (`NewsMediaOrganization`), `mainEntityOfPage`, `image`, and `isBasedOn` referencing underlying source coverage.
   - `BreadcrumbList` (`Home → News Recap → {Edition Title}`).
   - `ItemList` enumerating the featured weekly story arcs.
   - `CollectionPage` on `/recap` (the archive hub).
3. **Sitemaps, Feeds & Instant Indexing**:
   - Add dedicated `/sitemap-recaps.xml` (registered inside `/sitemap.xml` index).
   - Include published recaps in `/feed.xml`.
   - Trigger `IIndexNowService` automatically when a `WeeklyRecap` transitions to `Published`.
4. **Internal Link Equity & Trust Signals**:
   - Prominent links from Homepage (`NewsRecapSection`), `Navbar`, and `MobileBottomNav`.
   - Bidirectional internal links between `/recap/{slug}` story arcs/personalities and their corresponding `/story/{slug}` and `/topic/{slug}` pages (e.g., *"Featured in Weekly Recap: Dec 7–13, 2026"* badge/link on related Story and Topic pages).
   - Prominent editor byline, publication/update timestamps (WAT), source attribution (`rel="noopener noreferrer"`), and link to `/ai-disclosure`.
   - **Scope Boundary**: This plan stays strictly focused on Weekly News Recap and does not modify indexation rules for existing `/news/{slug}` pages.

---

## 5. Phased Implementation Plan

### Phase 1: Backend Data Model, Migration, Workflow & API (`src/NewsApi`)
1. **Entities** (`src/NewsApi/Models/` & `NewsDbContext.cs`):
   - `WeeklyRecap`: `Id`, `WeekKey` (unique, e.g., `2026-W50`), `Slug` (unique, e.g., `nigeria-news-recap-dec-7-13-2026`), `Title`, `MetaDescription`, `WeekStartUtc`, `WeekEndUtc`, `EditorialIntro`, `EditorNote`, `AuthorName` (default `"News Stand NG Editorial Desk"`), `AuthorRole`, `ReviewedBy`, `ReviewedAtUtc`, `AutoPublishAtUtc`, `IsAutoPublished`, `ScriptText`, `AudioUrl`, `AudioDurationSeconds`, `VideoUrl`, `ThumbnailUrl`, `MediaStatus` (`None` | `Queued` | `Processing` | `Ready` | `Failed`), `Status` (`Draft` | `PendingReview` | `Published` | `Archived`), `GeneratedAtUtc`, `PublishedAtUtc`, `UpdatedAtUtc`.
   - `WeeklyRecapItem`: `Id`, `WeeklyRecapId` (FK), `Category`, `Rank`, `Headline`, `RecapSummary`, `IsMultiWeekThread`, `ThreadStartedAtUtc`, `OriginContext`, `WeeklyDevelopment`, `CurrentOutcome`, `TimelineStepsJson`, `ScriptSegment`, `SourceCount`, `ArticleCount`, `PrevalenceScore`, `StoryClusterId`, `StoryClusterSlug`, `LeadArticleId`, `LeadArticleSlug`, `ImageUrl`, `PublishedAtUtc`.
   - `WeeklyRecapPersonality`: `Id`, `WeeklyRecapId` (FK), `TopicId`, `TopicSlug`, `Name`, `RoleOrTitle`, `PrimaryCategory`, `Rank`, `MentionCount`, `ClusterCount`, `WhatHappened`, `WhereItWent`, `ScriptSegment`, `ImageUrl`, `RelatedClusterIdsJson`.
   - Add EF Core migration for `WeeklyRecaps`, `WeeklyRecapItems`, and `WeeklyRecapPersonalities` (PostgreSQL + SQLite compatible).
2. **Services**:
   - `IRecapService` / `RecapService.cs`: Implements the 3-stage pipeline, keyword-rich slug generation via `ISlugService`, cached public queries (`GetLatestRecapAsync`, `GetRecapBySlugAsync`, `GetRecapEditionsAsync`, `GetRecapsForStoryOrTopicAsync`), admin CRUD/review/publish methods (`UpdateRecapDraftAsync`, `PublishRecapAsync`), `UpdateRecapMediaAsync`, and `IIndexNowService` notification on publish.
   - `RecapBackgroundService.cs`:
     - Generates the weekly edition in `PendingReview` status every **Sunday at 6:00 PM WAT** (`AutoPublishAtUtc` = **Monday 6:00 AM WAT**, configurable via `SystemSettingsService`).
     - Periodically checks for `PendingReview` editions past `AutoPublishAtUtc` and auto-publishes them with `AuthorName = "News Stand NG Editorial Desk"` and `IsAutoPublished = true` (triggering `IndexNow`).
     - Ensures an initial published/pending edition exists on startup if none is present.
3. **Controller** (`src/NewsApi/Controllers/RecapController.cs`):
   - **Public (Published editions only, OutputCache + ETag)**:
     - `GET /api/v1/recap/latest` (supports `?category=Politics`).
     - `GET /api/v1/recap/editions` (paginated archive of past published weeks).
     - `GET /api/v1/recap/{slug}` (specific published edition).
     - `GET /api/v1/recap/sitemap` (slugs + `UpdatedAtUtc` for `/sitemap-recaps.xml`).
   - **Admin / Internal (API-key / Admin-authorized)**:
     - `GET /api/v1/recap/admin/list` (includes `Draft`, `PendingReview`, `Published`).
     - `GET /api/v1/recap/admin/{id}` (full draft for editorial review).
     - `POST /api/v1/recap/generate` (manual generation trigger).
     - `PUT /api/v1/recap/admin/{id}` (edit intro, title, meta description, editor note, byline, story arcs, personalities).
     - `POST /api/v1/recap/admin/{id}/publish` (approve & publish immediately, sets `ReviewedBy` / `ReviewedAtUtc`, pings `IndexNow`).
     - `PATCH /api/v1/recap/{id}/media` (internal hook for future AI Audio/Video pipeline).

### Phase 2: Admin Dashboard Editorial Review UI (`src/AdminDashboard`)
1. **Recap Review Queue**: List editions by status (`PendingReview`, `Draft`, `Published`) with countdown to `AutoPublishAtUtc` and a `"Generate Draft Now"` button.
2. **Editorial Editor View**:
   - Edit `Title`, `MetaDescription`, `EditorialIntro`, `EditorNote`, `AuthorName`, and `AuthorRole`.
   - Review, reorder, edit, or remove individual `WeeklyRecapItem` story arcs and `WeeklyRecapPersonality` spotlights.
   - `"Save Draft"` and `"Approve & Publish"` actions (with immediate preview of the canonical URL and live status).

### Phase 3: Shared C# Client (`src/NigerianNewsGrid.Client`)
1. Add `src/NigerianNewsGrid.Client/Models/RecapModels.cs`:
   - `WeeklyRecapDto`, `RecapCategoryGroupDto`, `RecapItemDto`, `RecapPersonalityDto`, `RecapTimelineStepDto`, `RecapEditionSummaryDto`.
2. Add `GetLatestRecapAsync`, `GetRecapBySlugAsync`, and `GetRecapEditionsAsync` to `NewsApiClient.cs`.

### Phase 4: Website SSR & SEO (`src/NigerianNewsGrid.Web`)
1. **API Client** (`src/services/api.js`): Add `getLatestRecap`, `getRecapBySlug`, `getRecapEditions`, and `getRecapSitemapEntries`.
2. **Homepage Section** (`src/components/NewsRecapSection.jsx` + `app/routes/home.jsx` + `src/App.jsx`):
   - SSR-loaded `initialRecap` previewing top stories across **Politics**, **Business**, **Entertainment**, **International**, and **Other Categories**, plus a **"Personalities in the News"** strip and a `"Full Weekly Recap →"` CTA.
3. **Dedicated Recap Pages** (`app/routes/recap.jsx`, `app/routes/recap.$slug.jsx`, registered in `app/routes.js`):
   - Editorial header with byline (`AuthorName`, `AuthorRole`), week date range, `Published` / `Updated` timestamps, and `/ai-disclosure` link.
   - Week selector (archive), category filter pills, Personality Spotlights (*What Happened & Where It Went*), and Story Arc cards (*2-Week Thread* badge + *How It Started → This Week → Where It Stands* + links to `/story/{slug}` and attributed sources).
   - Future-ready Media Player bar (renders automatically when `audioUrl` / `videoUrl` is populated).
   - Full SSR meta tags (canonical, OG, Twitter Cards, `max-image-preview:large`), `AnalysisNewsArticle`, `BreadcrumbList`, and `ItemList` JSON-LD.
4. **Sitemaps, Feed & Internal Linking**:
   - Add `app/routes/sitemap-recaps[.]xml.jsx` and register it in `app/routes/sitemap[.]xml.jsx`.
   - Include published recaps in `app/routes/feed[.]xml.jsx`.
   - Add `"News Recap"` to `Navbar.jsx` and `MobileBottomNav.jsx`.
   - Add contextual `"Featured in Weekly Recap"` links on `app/routes/story.$slug.jsx` and `app/routes/topic.$slug.jsx` when referenced by a published recap.

### Phase 5: Mobile App (`NigerianNewGrid` - .NET MAUI)
1. **Recap Page & ViewModel** (`RecapPage.xaml`, `RecapPage.xaml.cs`, `ViewModels/RecapViewModel.cs`):
   - Register `"recap"` route in `AppShell.xaml.cs` and DI in `MauiProgram.cs`.
   - Week switcher, horizontal category filter chips, Personalities horizontal carousel, and Story Arc cards tapping through to `StoryClusterPage` or `ArticleWebPage`.
   - Future-ready Media Bar hooking into `AudioBriefingCoordinator` when `AudioUrl` is present.
2. **Entry Point**: Featured **"Weekly News Recap"** banner/card on `MainPage.xaml` and `DiscoverPage.xaml` (preserving the clean 4-tab `AppShell.xaml`).
3. **Offline Caching**: Persist latest `WeeklyRecapDto` in `NewsPersistenceService`.

### Phase 6: Verification & Tests
- **Backend Tests** (`tests/NewsApi.Tests/`): 14-day thread matching, personality ranking, AI synthesis + extractive fallback, `PendingReview` → auto-publish fallback timing, keyword-rich slug generation, `IndexNow` notification on publish, and `RecapController` public/admin endpoints.
- **Client Tests** (`tests/NewsApiClient.Tests/`): `NewsApiClient` deserialization for recap DTOs.
- **SEO & Build Checks**:
  - Verify raw SSR HTML (`curl -s`) on `/recap` and `/recap/{slug}` contains populated `<title>`, `<meta name="description">`, canonical URL, and valid `AnalysisNewsArticle` + `BreadcrumbList` JSON-LD.
  - Verify `/sitemap-recaps.xml` and `/sitemap.xml` pass XML validation.
  - `npm run build` (`NigerianNewsGrid.Web`) and `dotnet build` / `dotnet test` (`NewsApi`, `AdminDashboard`, `NigerianNewGrid`).

---

## 6. Future Phase: Scheduled AI Video & Audio Pipeline
1. Extend `TtsWorker` (or add a `RecapMediaWorker`) to poll published `WeeklyRecap` records where `MediaStatus == None`.
2. Synthesize weekly audio briefings from `ScriptText` / `ScriptSegment`s using the existing Tri-Tier Neural TTS (`en-NG-EzinneNeural` / `en-NG-Neural2-A`).
3. Render video recaps (headline cards + article images + captions + voiceover) via FFmpeg or AI video service.
4. Register generated assets via `PATCH /api/v1/recap/{id}/media` (`MediaStatus = Ready`).

---

## 7. Confirmed Decisions
- [x] **Unified Cadence Model**: Single `WeeklyRecaps` table extended with `Cadence` (`"Daily"` | `"Weekly"`), unique `WeekKey` (`yyyy-MM-dd` for Daily, `yyyy-Www` for Weekly), flat canonical URLs (`/recap/nigeria-daily-news-recap-{mmm}-{d}-{yyyy}` and `/recap/nigeria-news-recap-{mmm}-{d1}-{d2}-{yyyy}`), and `?cadence=` filtering across API, Client, Web, Admin, and MAUI.
- [x] **Mon–Sat Daily Schedule (WAT)**: Draft auto-generated **Mon–Sat 6:00 PM WAT** (`Recap:DailyGenerateHourWat = 18`) → **1-hour** review window (`Recap:DailyReviewWindowHours = 1`, `0` = immediate publish) → auto-publishes **7:00 PM WAT**. **No Daily Recap on Sundays.**
- [x] **Sunday Weekly Schedule (WAT)**: Draft auto-generated **Sunday 8:00 AM WAT** (`Recap:WeeklyGenerateHourWat = 8`) → **4-hour** review window (`Recap:ReviewWindowHours = 4`) → auto-publishes **Sunday 12:00 PM WAT** (configurable).
- [x] **Daily Comics Policy (`Recap:DailyComicMode`)**: Defaults to **`LeadOnly`** (1 hero editorial comic for the top story of each Daily Recap; Weekly continues generating comics for all stories; configurable to `All` or `None` in Admin Settings).
- [x] **Anti-Repetition & Edition Depth**: Daily editions skip stagnant clusters from the prior 2 Daily Recaps with no fresh 24h articles, cap at **8 stories total (max 2/category)** and **3 key newsmakers**. Weekly editions keep **3–5 stories/category**, **5–8 prominent personalities**, and **14-day story arcs**.
- [x] **Default Byline**: `"News Stand NG Editorial Desk"` on auto-publish; overridable by a named editor during review.
- [x] **SEO & Indexing**: Keyword-rich date slugs, `CollectionPage` + `AnalysisNewsArticle` + `BreadcrumbList` + `ItemList` JSON-LD, `/sitemap-recaps.xml`, `/sitemap-news.xml` (48h Google News window), `/feed.xml` inclusion, `IndexNow` ping on publish, and bidirectional internal links with `/news/:slug`, `/story/:slug`, and `/topic/:slug`.
- [x] **Mobile Navigation**: Featured Daily & Weekly Recap banner on `MainPage` and `DiscoverPage` opening `RecapPage` with `All` / `Daily` / `Weekly` cadence filter chips.
