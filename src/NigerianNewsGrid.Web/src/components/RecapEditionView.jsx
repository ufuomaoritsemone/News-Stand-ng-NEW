import React, { useState } from 'react';
import { Link } from 'react-router';
import {
  ArrowLeft,
  ArrowRight,
  Calendar,
  Clock,
  Layers,
  Users,
  Sparkles,
  Headphones,
  Video,
  ExternalLink,
  ShieldCheck,
  UserCheck,
} from 'lucide-react';
import Footer from './Footer';
import { getOptimizedImageUrl } from '../services/api';

function formatWatDate(iso) {
  if (!iso) return '';
  try {
    return new Date(iso).toLocaleDateString('en-NG', {
      month: 'short',
      day: 'numeric',
      year: 'numeric',
      timeZone: 'Africa/Lagos',
    });
  } catch {
    return '';
  }
}

export default function RecapEditionView({ recap, editions = [], isHub = false }) {
  const [selectedCategory, setSelectedCategory] = useState('All');
  const [archiveCadence, setArchiveCadence] = useState('All');

  if (!recap) {
    return (
      <div className="app-container" style={{ padding: '3rem 1rem', minHeight: '60vh' }}>
        <Link to="/" style={{ display: 'inline-flex', alignItems: 'center', gap: '0.4rem', marginBottom: '1.5rem' }}>
          <ArrowLeft size={16} /> Back to Headlines
        </Link>
        <h1>Daily &amp; Weekly News Recaps</h1>
        <p style={{ color: 'var(--text-secondary, #9ca3af)' }}>
          The latest News Recap edition is being prepared by the News Stand NG Editorial Desk. Please check back shortly.
        </p>
        <Footer />
      </div>
    );
  }

  const isDaily = String(recap.cadence || '').toLowerCase() === 'daily';
  const categories = Array.isArray(recap.categories) ? recap.categories : [];
  const personalities = Array.isArray(recap.personalities) ? recap.personalities : [];
  const visibleGroups =
    selectedCategory === 'All'
      ? categories
      : categories.filter((c) => c.category.toLowerCase() === selectedCategory.toLowerCase());

  const filteredEditions =
    archiveCadence === 'All'
      ? editions
      : editions.filter((ed) => String(ed.cadence || 'Weekly').toLowerCase() === archiveCadence.toLowerCase());

  const hasMedia = Boolean(recap.audioUrl || recap.videoUrl);

  return (
    <div style={{ minHeight: '100vh' }}>
      {/* Consistent Site Masthead Header */}
      <header className="article-page-header">
        <div className="article-header-container">
          <Link to="/" className="article-header-back-btn" title="Back to Headlines">
            <ArrowLeft size={18} />
            <span>Headlines</span>
          </Link>

          <Link to="/" className="article-header-brand">
            <span className="brand-dot" />
            <span className="brand-title">News Stand NG</span>
          </Link>

          <Link
            to="/recap"
            style={{ fontSize: '0.84rem', fontWeight: 700, color: 'var(--accent-primary, #e11d48)', textDecoration: 'none' }}
          >
            News Recaps
          </Link>
        </div>
      </header>

      <main className="app-container" style={{ maxWidth: '1040px', margin: '0 auto', padding: '1.5rem 1rem 3rem' }}>
        {/* Breadcrumb Navigation */}
        <nav aria-label="Breadcrumb" style={{ display: 'flex', alignItems: 'center', gap: '0.5rem', fontSize: '0.85rem', marginBottom: '1.25rem', color: 'var(--text-muted, #9ca3af)' }}>
          <Link to="/" style={{ color: 'inherit', textDecoration: 'none' }}>Home</Link>
          <span>/</span>
          <Link to="/recap" style={{ color: 'inherit', textDecoration: 'none' }}>News Recap</Link>
          {!isHub && (
            <>
              <span>/</span>
              <span style={{ color: 'var(--text-primary, inherit)' }}>{recap.weekKey}</span>
            </>
          )}
        </nav>

        {/* Editorial Header */}
        <header style={{ marginBottom: '1.75rem' }}>
          <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '0.6rem', marginBottom: '0.6rem', fontSize: '0.8rem', fontWeight: 700, textTransform: 'uppercase', letterSpacing: '0.06em', color: 'var(--accent-primary, #e11d48)' }}>
            <Sparkles size={14} />
            <span>{isDaily ? 'Original Daily Editorial Digest' : 'Original Weekly Editorial Synthesis'}</span>
            <span style={{ color: 'var(--text-muted, #9ca3af)', fontWeight: 500, textTransform: 'none' }}>
              · {isDaily ? formatWatDate(recap.weekEndUtc) : `${formatWatDate(recap.weekStartUtc)} – ${formatWatDate(recap.weekEndUtc)}`}
            </span>
          </div>

          <h1 style={{ margin: '0 0 0.75rem', fontSize: 'clamp(1.75rem, 3.5vw, 2.45rem)', lineHeight: 1.2 }}>
            {isHub ? 'Daily & Weekly News Recaps — Original Nigerian Analysis' : recap.title}
          </h1>
          {isHub && (
            <div style={{ fontSize: '1.05rem', fontWeight: 700, marginBottom: '0.65rem' }}>
              Latest {isDaily ? 'Daily' : 'Weekly'} Edition:{' '}
              <Link to={`/recap/${recap.slug}`} style={{ color: 'var(--accent-primary, #e11d48)', textDecoration: 'none' }}>
                {recap.title}
              </Link>
            </div>
          )}

          {/* E-E-A-T Byline & Transparency Metadata */}
          <div
            style={{
              display: 'flex',
              flexWrap: 'wrap',
              alignItems: 'center',
              gap: '1rem',
              fontSize: '0.86rem',
              color: 'var(--text-muted, #9ca3af)',
              paddingBottom: '1rem',
              borderBottom: '1px solid var(--border-color, rgba(255,255,255,0.1))',
            }}
          >
            <span style={{ display: 'inline-flex', alignItems: 'center', gap: '0.35rem', color: 'var(--text-primary, inherit)', fontWeight: 600 }}>
              <UserCheck size={15} />
              By {recap.authorName || 'News Stand NG Editorial Desk'}
              {recap.authorRole ? ` · ${recap.authorRole}` : ''}
            </span>
            {recap.publishedAtUtc && (
              <span style={{ display: 'inline-flex', alignItems: 'center', gap: '0.35rem' }}>
                <Calendar size={14} /> Published {formatWatDate(recap.publishedAtUtc)}
              </span>
            )}
            <Link
              to="/ai-disclosure"
              style={{ display: 'inline-flex', alignItems: 'center', gap: '0.3rem', color: 'inherit', textDecoration: 'underline' }}
            >
              <ShieldCheck size={14} /> Editorial &amp; AI Transparency
            </Link>
          </div>

          {/* Editorial Intro */}
          {recap.editorialIntro && (
            <p style={{ fontSize: '1.08rem', lineHeight: 1.7, marginTop: '1.1rem', color: 'var(--text-secondary, inherit)' }}>
              {recap.editorialIntro}
            </p>
          )}

          {/* Optional Human Editor's Note */}
          {recap.editorNote && (
            <aside
              style={{
                marginTop: '1rem',
                padding: '0.9rem 1.1rem',
                borderLeft: '3px solid var(--accent-primary, #e11d48)',
                background: 'var(--bg-card, rgba(255,255,255,0.03))',
                borderRadius: '0 10px 10px 0',
                fontSize: '0.92rem',
              }}
            >
              <strong>Editor&apos;s Note:</strong> {recap.editorNote}
            </aside>
          )}
        </header>

        {/* Future-Ready Audio / Video Media Bar (auto-renders when populated) */}
        {hasMedia && (
          <section
            aria-label="Weekly Recap Audio and Video"
            style={{
              marginBottom: '1.75rem',
              padding: '1rem 1.25rem',
              borderRadius: '14px',
              border: '1px solid var(--border-color, rgba(255,255,255,0.12))',
              background: 'var(--bg-card, #111827)',
            }}
          >
            <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '1rem', justifyContent: 'space-between' }}>
              <div style={{ display: 'flex', alignItems: 'center', gap: '0.5rem', fontWeight: 700 }}>
                {recap.videoUrl ? <Video size={18} /> : <Headphones size={18} />}
                <span>{isDaily ? "Listen or Watch Today's Recap" : "Listen or Watch This Week's Recap"}</span>
              </div>
              {recap.audioUrl && (
                <audio controls preload="none" src={recap.audioUrl} style={{ width: '100%', maxWidth: '460px' }} />
              )}
              {recap.videoUrl && (
                <video controls preload="none" poster={recap.thumbnailUrl || undefined} src={recap.videoUrl} style={{ width: '100%', borderRadius: '10px', marginTop: '0.5rem' }} />
              )}
            </div>
          </section>
        )}

        {/* Edition Archive Selector (Daily + Weekly with Cadence Filter) */}
        {editions.length > 1 && (
          <div style={{ display: 'flex', flexDirection: 'column', gap: '0.55rem', marginBottom: '1.25rem' }}>
            <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '0.45rem' }}>
              <span style={{ fontSize: '0.82rem', fontWeight: 700, color: 'var(--text-muted, #9ca3af)' }}>Editions:</span>
              {['All', 'Daily', 'Weekly'].map((cad) => {
                const active = archiveCadence === cad;
                return (
                  <button
                    key={cad}
                    type="button"
                    onClick={() => setArchiveCadence(cad)}
                    style={{
                      padding: '0.22rem 0.65rem',
                      borderRadius: '999px',
                      fontSize: '0.76rem',
                      fontWeight: 700,
                      border: '1px solid var(--border-color, rgba(255,255,255,0.16))',
                      background: active ? 'var(--accent-primary, #e11d48)' : 'transparent',
                      color: active ? '#fff' : 'inherit',
                      cursor: 'pointer',
                    }}
                  >
                    {cad === 'Weekly' ? 'Sunday Weekly' : cad}
                  </button>
                );
              })}
            </div>
            <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '0.45rem' }}>
              {filteredEditions.slice(0, 10).map((ed) => {
                const isCurrent = ed.slug === recap.slug;
                const edIsDaily = String(ed.cadence || 'Weekly').toLowerCase() === 'daily';
                return (
                  <Link
                    key={ed.id}
                    to={`/recap/${ed.slug}`}
                    style={{
                      padding: '0.3rem 0.72rem',
                      borderRadius: '8px',
                      fontSize: '0.79rem',
                      fontWeight: isCurrent ? 700 : 500,
                      textDecoration: 'none',
                      border: '1px solid var(--border-color, rgba(255,255,255,0.14))',
                      background: isCurrent ? 'var(--accent-primary, #e11d48)' : 'transparent',
                      color: isCurrent ? '#fff' : 'inherit',
                    }}
                  >
                    <span style={{ opacity: 0.78, marginRight: '0.3rem', fontSize: '0.7rem', textTransform: 'uppercase' }}>
                      {edIsDaily ? 'Daily' : 'Weekly'}
                    </span>
                    {ed.weekKey}
                  </Link>
                );
              })}
            </div>
          </div>
        )}

        {/* Prominent Personalities Spotlight */}
        {personalities.length > 0 && (
          <section aria-labelledby="personalities-heading" style={{ marginBottom: '2.25rem' }}>
            <h2 id="personalities-heading" style={{ display: 'flex', alignItems: 'center', gap: '0.5rem', fontSize: '1.35rem', marginBottom: '1rem' }}>
              <Users size={20} /> {isDaily ? 'Key Newsmakers Today' : 'Prominent Personalities This Week'}
            </h2>
            <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(280px, 1fr))', gap: '1rem' }}>
              {personalities.map((p) => (
                <article
                  key={p.id}
                  id={`personality-${p.id}`}
                  style={{
                    padding: '1.1rem',
                    borderRadius: '12px',
                    border: '1px solid var(--border-color, rgba(255,255,255,0.1))',
                    background: 'var(--bg-card, rgba(255,255,255,0.03))',
                  }}
                >
                  <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'baseline', gap: '0.5rem', marginBottom: '0.35rem' }}>
                    <h3 style={{ margin: 0, fontSize: '1.05rem' }}>
                      {p.topicSlug ? (
                        <Link to={`/topic/${p.topicSlug}`} style={{ color: 'inherit', textDecoration: 'none' }}>
                          {p.name}
                        </Link>
                      ) : (
                        p.name
                      )}
                    </h3>
                    <span style={{ fontSize: '0.75rem', color: 'var(--text-muted, #9ca3af)' }}>
                      {p.mentionCount} mentions · {p.primaryCategory}
                    </span>
                  </div>
                  {p.roleOrTitle && (
                    <div style={{ fontSize: '0.8rem', color: 'var(--accent-primary, #e11d48)', fontWeight: 600, marginBottom: '0.5rem' }}>
                      {p.roleOrTitle}
                    </div>
                  )}
                  <p style={{ margin: '0 0 0.5rem', fontSize: '0.88rem', lineHeight: 1.55 }}>
                    <strong>What happened:</strong> {p.whatHappened}
                  </p>
                  <p style={{ margin: 0, fontSize: '0.88rem', lineHeight: 1.55, color: 'var(--text-secondary, #cbd5e1)' }}>
                    <strong>Where it went:</strong> {p.whereItWent}
                  </p>
                </article>
              ))}
            </div>
          </section>
        )}

        {/* Category Filter Pills */}
        {categories.length > 0 && (
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: '0.5rem', marginBottom: '1.5rem' }}>
            {['All', ...categories.map((c) => c.category)].map((cat) => {
              const active = selectedCategory === cat;
              return (
                <button
                  key={cat}
                  type="button"
                  onClick={() => setSelectedCategory(cat)}
                  style={{
                    padding: '0.45rem 1rem',
                    borderRadius: '999px',
                    border: '1px solid var(--border-color, rgba(255,255,255,0.14))',
                    background: active ? 'var(--accent-primary, #e11d48)' : 'transparent',
                    color: active ? '#fff' : 'inherit',
                    fontWeight: 600,
                    fontSize: '0.86rem',
                    cursor: 'pointer',
                  }}
                >
                  {cat}
                </button>
              );
            })}
          </div>
        )}

        {/* Story Arcs Grouped by Category */}
        {visibleGroups.map((group) => (
          <section key={group.category} style={{ marginBottom: '2.25rem' }}>
            <h2 style={{ fontSize: '1.35rem', marginBottom: '1rem', paddingBottom: '0.4rem', borderBottom: '2px solid var(--accent-primary, #e11d48)', display: 'inline-block' }}>
              {group.category}
            </h2>
            <div style={{ display: 'flex', flexDirection: 'column', gap: '1.25rem' }}>
              {(group.items || []).map((item) => (
                <article
                  key={item.id}
                  id={`story-${item.id}`}
                  style={{
                    padding: '1.25rem',
                    borderRadius: '14px',
                    border: '1px solid var(--border-color, rgba(255,255,255,0.1))',
                    background: 'var(--bg-card, rgba(255,255,255,0.03))',
                  }}
                >
                  <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '0.6rem', marginBottom: '0.5rem', fontSize: '0.8rem' }}>
                    <span style={{ fontWeight: 700, color: 'var(--accent-primary, #e11d48)' }}>#{item.rank} {group.category}</span>
                    {item.isMultiWeekThread && (
                      <span style={{ display: 'inline-flex', alignItems: 'center', gap: '0.25rem', padding: '0.15rem 0.6rem', borderRadius: '999px', background: 'rgba(245, 158, 11, 0.16)', color: '#f59e0b', fontWeight: 700 }}>
                        <Clock size={12} /> {isDaily ? 'Continuing Thread' : '2-Week Thread'}
                      </span>
                    )}
                    <span style={{ color: 'var(--text-muted, #9ca3af)' }}>
                      <Layers size={12} style={{ verticalAlign: 'middle' }} /> {item.sourceCount} {item.sourceCount === 1 ? 'outlet' : 'outlets'} · {item.articleCount} {item.articleCount === 1 ? 'report' : 'reports'}
                    </span>
                  </div>

                  <h3 style={{ margin: '0 0 0.65rem', fontSize: '1.25rem', lineHeight: 1.32 }}>
                    <Link
                      to={`/recap/${recap.slug}/${item.slug || item.id}`}
                      style={{ color: 'inherit', textDecoration: 'none' }}
                    >
                      {item.headline}
                    </Link>
                  </h3>

                  {/* Newspaper Editorial Comic Frame (falls back to article ImageUrl) */}
                  {(item.comicImageUrl || item.imageUrl) && (
                    <figure
                      style={{
                        margin: '0 0 1rem',
                        borderRadius: '12px',
                        overflow: 'hidden',
                        border: '1px solid var(--border-color, rgba(255,255,255,0.12))',
                        background: '#0f172a',
                      }}
                    >
                      <Link to={`/recap/${recap.slug}/${item.slug || item.id}`} style={{ display: 'block' }}>
                        <img
                          src={item.comicImageUrl || getOptimizedImageUrl(item.imageUrl, 960)}
                          alt={item.comicCaption || `Editorial cartoon illustrating ${item.headline}`}
                          width="1200"
                          height="675"
                          loading={item.rank === 1 && group.category === 'Politics' ? 'eager' : 'lazy'}
                          style={{
                            width: '100%',
                            height: 'auto',
                            aspectRatio: '16 / 9',
                            objectFit: 'cover',
                            display: 'block',
                          }}
                        />
                      </Link>
                      {item.comicCaption && (
                        <figcaption
                          style={{
                            padding: '0.55rem 0.85rem',
                            fontSize: '0.82rem',
                            fontStyle: 'italic',
                            color: 'var(--text-muted, #9ca3af)',
                            borderTop: '1px solid var(--border-color, rgba(255,255,255,0.08))',
                          }}
                        >
                          {item.comicCaption} — <strong>News Stand NG Editorial Cartoon</strong>
                        </figcaption>
                      )}
                    </figure>
                  )}

                  {/* Concise Executive Deck (Full multi-paragraph original narrative lives exclusively on /recap/{slug}/{storySlug} to avoid duplicate content cannibalization) */}
                  <p style={{ margin: '0 0 0.95rem', lineHeight: 1.65, fontSize: '0.98rem', color: 'var(--text-secondary, inherit)' }}>
                    {item.recapSummary}
                  </p>

                  {/* Compact Key Takeaway Highlight */}
                  {item.currentOutcome && (
                    <div style={{ padding: '0.65rem 0.85rem', borderRadius: '10px', background: 'rgba(16, 185, 129, 0.08)', marginBottom: '0.95rem', fontSize: '0.86rem', lineHeight: 1.5 }}>
                      <strong style={{ color: '#10b981', textTransform: 'uppercase', fontSize: '0.73rem', letterSpacing: '0.04em', marginRight: '0.4rem' }}>
                        Where It Stands:
                      </strong>
                      {item.currentOutcome}
                    </div>
                  )}

                  {/* Primary CTA to Canonical Standalone Original Story + Source Cluster Links */}
                  <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '0.9rem', fontSize: '0.86rem' }}>
                    <Link
                      to={`/recap/${recap.slug}/${item.slug || item.id}`}
                      className="btn-primary"
                      style={{
                        display: 'inline-flex',
                        alignItems: 'center',
                        gap: '0.4rem',
                        padding: '0.5rem 0.95rem',
                        borderRadius: '8px',
                        fontWeight: 700,
                        textDecoration: 'none',
                      }}
                    >
                      <span>Read Full Original Story</span>
                      <ArrowRight size={14} />
                    </Link>
                    {item.storyClusterSlug && (
                      <Link to={`/story/${item.storyClusterSlug}`} style={{ display: 'inline-flex', alignItems: 'center', gap: '0.3rem', fontWeight: 600 }}>
                        Multi-source coverage <ExternalLink size={13} />
                      </Link>
                    )}
                    {item.leadArticleSlug && (
                      <Link to={`/news/${item.leadArticleSlug}`} style={{ display: 'inline-flex', alignItems: 'center', gap: '0.3rem', color: 'var(--text-muted, #9ca3af)' }}>
                        Lead report <ExternalLink size={13} />
                      </Link>
                    )}
                  </div>
                </article>
              ))}
            </div>
          </section>
        ))}
        {/* Past Editions Archive Grid (Hub discovery) */}
        {isHub && filteredEditions.length > 1 && (
          <section aria-labelledby="recap-archive-heading" style={{ marginTop: '2.5rem', paddingTop: '1.5rem', borderTop: '1px solid var(--border-color, rgba(255,255,255,0.1))' }}>
            <h2 id="recap-archive-heading" style={{ fontSize: '1.3rem', marginBottom: '1rem' }}>
              {archiveCadence === 'Daily'
                ? 'Past Daily Recap Editions (Mon–Sat)'
                : archiveCadence === 'Weekly'
                  ? 'Past Sunday Weekly Recap Editions'
                  : 'Past Daily & Weekly Recap Editions'}
            </h2>
            <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(260px, 1fr))', gap: '1rem' }}>
              {filteredEditions.map((ed) => {
                const edIsDaily = String(ed.cadence || 'Weekly').toLowerCase() === 'daily';
                return (
                  <Link
                    key={ed.id}
                    to={`/recap/${ed.slug}`}
                    style={{
                      display: 'block',
                      padding: '1rem',
                      borderRadius: '12px',
                      border: '1px solid var(--border-color, rgba(255,255,255,0.1))',
                      background: 'var(--bg-card, rgba(255,255,255,0.03))',
                      textDecoration: 'none',
                      color: 'inherit',
                    }}
                  >
                    <div style={{ fontSize: '0.76rem', fontWeight: 700, color: 'var(--accent-primary, #e11d48)', marginBottom: '0.3rem' }}>
                      {edIsDaily ? 'DAILY' : 'WEEKLY'} · {ed.weekKey} · {ed.storyCount} Original Stories
                    </div>
                    <div style={{ fontWeight: 700, fontSize: '0.96rem', lineHeight: 1.35, marginBottom: '0.35rem' }}>
                      {ed.title}
                    </div>
                    {ed.metaDescription && (
                      <p style={{ margin: 0, fontSize: '0.82rem', color: 'var(--text-muted, #9ca3af)', lineHeight: 1.45 }}>
                        {ed.metaDescription}
                      </p>
                    )}
                  </Link>
                );
              })}
            </div>
          </section>
        )}
      </main>
      <Footer />
    </div>
  );
}
