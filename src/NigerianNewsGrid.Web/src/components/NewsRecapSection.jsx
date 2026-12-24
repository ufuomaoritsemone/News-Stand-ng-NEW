import React, { useState, useEffect } from 'react';
import { Link } from 'react-router';
import { ArrowRight, Layers, Users, Sparkles, Clock } from 'lucide-react';
import { getOptimizedImageUrl } from '../services/api';

function formatRecapPeriod(startUtc, endUtc, isDaily) {
  if (!endUtc) return '';
  try {
    const end = new Date(endUtc);
    const opts = { month: 'short', day: 'numeric', timeZone: 'Africa/Lagos' };
    if (isDaily || !startUtc) {
      return end.toLocaleDateString('en-NG', { ...opts, year: 'numeric' });
    }
    const start = new Date(startUtc);
    return `${start.toLocaleDateString('en-NG', opts)} – ${end.toLocaleDateString('en-NG', { ...opts, year: 'numeric' })}`;
  } catch {
    return '';
  }
}

/**
 * Picks up to `limit` diverse stories round-robin across categories so SSR HTML surfaces
 * original Recap links for every beat (Politics, Business, Entertainment, International, etc.).
 */
function pickDiversePreviewItems(categories, limit = 6) {
  const queues = categories.map((g) => [...(g.items || [])]).filter((q) => q.length > 0);
  const picked = [];
  while (picked.length < limit && queues.some((q) => q.length > 0)) {
    for (const q of queues) {
      if (picked.length >= limit) break;
      if (q.length > 0) picked.push(q.shift());
    }
  }
  return picked;
}

export default function NewsRecapSection({ recap, initialCategory = 'All' }) {
  const [activeCategory, setActiveCategory] = useState(initialCategory || 'All');

  useEffect(() => {
    setActiveCategory(initialCategory || 'All');
  }, [initialCategory]);

  if (!recap || !recap.slug) return null;

  const categories = Array.isArray(recap.categories) ? recap.categories : [];
  const personalities = Array.isArray(recap.personalities) ? recap.personalities : [];

  const isCategoryScoped =
    initialCategory &&
    initialCategory !== 'All' &&
    categories.some((c) => c.category.toLowerCase() === initialCategory.toLowerCase());

  if (initialCategory && initialCategory !== 'All' && !isCategoryScoped) {
    return null;
  }

  const visibleGroups =
    activeCategory === 'All'
      ? categories
      : categories.filter((c) => c.category.toLowerCase() === activeCategory.toLowerCase());

  const previewItems =
    activeCategory === 'All'
      ? pickDiversePreviewItems(categories, 6)
      : visibleGroups.flatMap((g) => g.items || []).slice(0, 6);

  if (previewItems.length === 0) return null;

  const isDaily = String(recap.cadence || '').toLowerCase() === 'daily';
  const periodLabel = formatRecapPeriod(recap.weekStartUtc, recap.weekEndUtc, isDaily);
  const cadenceWord = isDaily ? 'Daily' : 'Weekly';

  return (
    <section
      className="app-container"
      aria-labelledby="weekly-recap-heading"
      style={{ marginTop: '1.5rem', marginBottom: '2rem' }}
    >
      <div
        style={{
          background: 'var(--bg-card, #111827)',
          border: '1px solid var(--border-color, rgba(255,255,255,0.1))',
          borderRadius: '16px',
          padding: '1.5rem',
        }}
      >
        <div
          style={{
            display: 'flex',
            flexWrap: 'wrap',
            justifyContent: 'space-between',
            alignItems: 'flex-start',
            gap: '1rem',
            marginBottom: '1rem',
          }}
        >
          <div style={{ maxWidth: '720px' }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: '0.5rem', fontSize: '0.78rem', fontWeight: 700, textTransform: 'uppercase', letterSpacing: '0.06em', color: 'var(--accent-primary, #e11d48)', marginBottom: '0.35rem' }}>
              <Sparkles size={14} />
              <span>
                {isCategoryScoped
                  ? `Original ${initialCategory} ${cadenceWord} Recap`
                  : isDaily
                    ? 'Original Daily Editorial Digest'
                    : 'Original Weekly Editorial Recap'}
              </span>
              {periodLabel && (
                <span style={{ color: 'var(--text-muted, #9ca3af)', fontWeight: 500, textTransform: 'none' }}>
                  · {periodLabel}
                </span>
              )}
            </div>
            <h2 id="weekly-recap-heading" style={{ margin: 0, fontSize: '1.45rem', lineHeight: 1.25 }}>
              <Link to={`/recap/${recap.slug}`} style={{ color: 'inherit', textDecoration: 'none' }}>
                {recap.title}
              </Link>
            </h2>
            {recap.editorialIntro && (
              <p style={{ margin: '0.5rem 0 0', color: 'var(--text-secondary, #cbd5e1)', fontSize: '0.95rem', lineHeight: 1.55 }}>
                {recap.editorialIntro}
              </p>
            )}
          </div>

          <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '0.55rem' }}>
            <Link
              to={`/recap/${recap.slug}`}
              className="btn-primary"
              style={{
                display: 'inline-flex',
                alignItems: 'center',
                gap: '0.45rem',
                padding: '0.65rem 1.1rem',
                borderRadius: '10px',
                textDecoration: 'none',
                fontWeight: 600,
                fontSize: '0.9rem',
                whiteSpace: 'nowrap',
              }}
            >
              <span>Full {cadenceWord} Recap</span>
              <ArrowRight size={16} />
            </Link>
            <Link
              to="/recap"
              style={{
                display: 'inline-flex',
                alignItems: 'center',
                padding: '0.62rem 0.9rem',
                borderRadius: '10px',
                border: '1px solid var(--border-color, rgba(255,255,255,0.16))',
                textDecoration: 'none',
                color: 'inherit',
                fontWeight: 600,
                fontSize: '0.84rem',
                whiteSpace: 'nowrap',
              }}
            >
              All Recaps
            </Link>
          </div>
        </div>

        {/* Category Filter Pills (shown on Homepage) */}
        {!isCategoryScoped && categories.length > 0 && (
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: '0.5rem', marginBottom: '1rem' }}>
            {['All', ...categories.map((c) => c.category)].map((cat) => {
              const active = activeCategory === cat;
              return (
                <button
                  key={cat}
                  type="button"
                  onClick={() => setActiveCategory(cat)}
                  style={{
                    padding: '0.35rem 0.85rem',
                    borderRadius: '999px',
                    border: '1px solid var(--border-color, rgba(255,255,255,0.14))',
                    background: active ? 'var(--accent-primary, #e11d48)' : 'transparent',
                    color: active ? '#fff' : 'inherit',
                    fontSize: '0.82rem',
                    fontWeight: 600,
                    cursor: 'pointer',
                  }}
                >
                  {cat}
                </button>
              );
            })}
          </div>
        )}

        {/* Original Story Arcs Preview Grid (6 diverse SSR-crawled story links) */}
        <div
          style={{
            display: 'grid',
            gridTemplateColumns: 'repeat(auto-fit, minmax(280px, 1fr))',
            gap: '1.25rem',
            marginBottom: !isCategoryScoped && personalities.length > 0 ? '1.25rem' : 0,
          }}
        >
          {previewItems.map((item, idx) => {
            const storyHref = `/recap/${recap.slug}/${item.slug || item.id}`;
            const thumbSrc = item.comicImageUrl
              ? item.comicImageUrl
              : (item.imageUrl ? getOptimizedImageUrl(item.imageUrl, 640) : null);

            return (
              <article
                key={item.id}
                style={{
                  border: '1px solid var(--border-color, rgba(255,255,255,0.08))',
                  borderRadius: '12px',
                  padding: '1rem',
                  background: 'var(--bg-subtle, rgba(255,255,255,0.02))',
                  display: 'flex',
                  flexDirection: 'column',
                  justifyContent: 'space-between',
                }}
              >
                <div>
                  {thumbSrc && (
                    <Link
                      to={storyHref}
                      style={{ display: 'block', marginBottom: '0.65rem', borderRadius: '8px', overflow: 'hidden' }}
                    >
                      <img
                        src={thumbSrc}
                        alt={item.comicCaption || item.headline}
                        width="600"
                        height="338"
                        loading={idx < 2 ? 'eager' : 'lazy'}
                        style={{
                          width: '100%',
                          height: 'auto',
                          aspectRatio: '16 / 9',
                          objectFit: 'cover',
                          display: 'block',
                        }}
                      />
                    </Link>
                  )}
                  <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '0.4rem', marginBottom: '0.45rem', fontSize: '0.75rem' }}>
                    <span style={{ fontWeight: 700, color: 'var(--accent-primary, #e11d48)' }}>{item.category}</span>
                    {item.isMultiWeekThread && (
                      <span
                        style={{
                          display: 'inline-flex',
                          alignItems: 'center',
                          gap: '0.25rem',
                          padding: '0.1rem 0.5rem',
                          borderRadius: '999px',
                          background: 'rgba(245, 158, 11, 0.16)',
                          color: '#f59e0b',
                          fontWeight: 600,
                        }}
                      >
                        <Clock size={11} /> {isDaily ? 'Continuing Story' : '2-Week Thread'}
                      </span>
                    )}
                    <span style={{ color: 'var(--text-muted, #9ca3af)' }}>
                      <Layers size={11} style={{ verticalAlign: 'middle' }} /> {item.sourceCount} {item.sourceCount === 1 ? 'source' : 'sources'}
                    </span>
                  </div>
                  <h3 style={{ margin: '0 0 0.45rem', fontSize: '1rem', lineHeight: 1.35 }}>
                    <Link to={storyHref} style={{ color: 'inherit', textDecoration: 'none' }}>
                      {item.headline}
                    </Link>
                  </h3>
                  <p style={{ margin: '0 0 0.75rem', fontSize: '0.86rem', color: 'var(--text-secondary, #cbd5e1)', lineHeight: 1.5 }}>
                    {item.recapSummary}
                  </p>
                </div>
                <Link
                  to={storyHref}
                  style={{
                    display: 'inline-flex',
                    alignItems: 'center',
                    gap: '0.35rem',
                    fontSize: '0.82rem',
                    fontWeight: 700,
                    color: 'var(--accent-primary, #e11d48)',
                    textDecoration: 'none',
                  }}
                >
                  <span>Read original analysis</span>
                  <ArrowRight size={13} />
                </Link>
              </article>
            );
          })}
        </div>

        {/* Personalities in the News Strip */}
        {!isCategoryScoped && personalities.length > 0 && (
          <div style={{ borderTop: '1px solid var(--border-color, rgba(255,255,255,0.08))', paddingTop: '1rem' }}>
            <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', marginBottom: '0.65rem' }}>
              <span style={{ display: 'inline-flex', alignItems: 'center', gap: '0.4rem', fontSize: '0.84rem', fontWeight: 700 }}>
                <Users size={15} /> {isDaily ? 'Key Newsmakers Today' : 'Personalities in the News'}
              </span>
              <span style={{ fontSize: '0.78rem', color: 'var(--text-muted, #9ca3af)' }}>
                By {recap.authorName || 'News Stand NG Editorial Desk'}
              </span>
            </div>
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: '0.5rem' }}>
              {personalities.slice(0, 6).map((p) => (
                <Link
                  key={p.id}
                  to={p.topicSlug ? `/topic/${p.topicSlug}` : `/recap/${recap.slug}#personality-${p.id}`}
                  style={{
                    display: 'inline-flex',
                    alignItems: 'center',
                    gap: '0.35rem',
                    padding: '0.4rem 0.75rem',
                    borderRadius: '999px',
                    border: '1px solid var(--border-color, rgba(255,255,255,0.12))',
                    fontSize: '0.82rem',
                    textDecoration: 'none',
                    color: 'inherit',
                  }}
                >
                  <strong>{p.name}</strong>
                  <span style={{ color: 'var(--text-muted, #9ca3af)' }}>({p.mentionCount})</span>
                </Link>
              ))}
            </div>
          </div>
        )}
      </div>
    </section>
  );
}
