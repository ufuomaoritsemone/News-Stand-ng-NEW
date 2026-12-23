import React, { useState } from 'react';
import { Link } from 'react-router';
import {
  ArrowLeft,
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

  if (!recap) {
    return (
      <div className="app-container" style={{ padding: '3rem 1rem', minHeight: '60vh' }}>
        <Link to="/" style={{ display: 'inline-flex', alignItems: 'center', gap: '0.4rem', marginBottom: '1.5rem' }}>
          <ArrowLeft size={16} /> Back to Headlines
        </Link>
        <h1>Weekly News Recap</h1>
        <p style={{ color: 'var(--text-secondary, #9ca3af)' }}>
          The first Weekly News Recap edition is being prepared by the News Stand NG Editorial Desk. Please check back shortly.
        </p>
        <Footer />
      </div>
    );
  }

  const categories = Array.isArray(recap.categories) ? recap.categories : [];
  const personalities = Array.isArray(recap.personalities) ? recap.personalities : [];
  const visibleGroups =
    selectedCategory === 'All'
      ? categories
      : categories.filter((c) => c.category.toLowerCase() === selectedCategory.toLowerCase());

  const hasMedia = Boolean(recap.audioUrl || recap.videoUrl);

  return (
    <div style={{ minHeight: '100vh' }}>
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
            <span>Original Weekly Editorial Synthesis</span>
            <span style={{ color: 'var(--text-muted, #9ca3af)', fontWeight: 500, textTransform: 'none' }}>
              · {formatWatDate(recap.weekStartUtc)} – {formatWatDate(recap.weekEndUtc)}
            </span>
          </div>

          <h1 style={{ margin: '0 0 0.75rem', fontSize: 'clamp(1.75rem, 3.5vw, 2.45rem)', lineHeight: 1.2 }}>
            {recap.title}
          </h1>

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
                <span>Listen or Watch This Week&apos;s Recap</span>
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

        {/* Week Archive Selector */}
        {editions.length > 1 && (
          <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '0.5rem', marginBottom: '1.25rem' }}>
            <span style={{ fontSize: '0.82rem', fontWeight: 700, color: 'var(--text-muted, #9ca3af)' }}>Editions:</span>
            {editions.slice(0, 8).map((ed) => {
              const isCurrent = ed.slug === recap.slug;
              return (
                <Link
                  key={ed.id}
                  to={`/recap/${ed.slug}`}
                  style={{
                    padding: '0.3rem 0.75rem',
                    borderRadius: '8px',
                    fontSize: '0.8rem',
                    fontWeight: isCurrent ? 700 : 500,
                    textDecoration: 'none',
                    border: '1px solid var(--border-color, rgba(255,255,255,0.14))',
                    background: isCurrent ? 'var(--accent-primary, #e11d48)' : 'transparent',
                    color: isCurrent ? '#fff' : 'inherit',
                  }}
                >
                  {ed.weekKey}
                </Link>
              );
            })}
          </div>
        )}

        {/* Prominent Personalities Spotlight */}
        {personalities.length > 0 && (
          <section aria-labelledby="personalities-heading" style={{ marginBottom: '2.25rem' }}>
            <h2 id="personalities-heading" style={{ display: 'flex', alignItems: 'center', gap: '0.5rem', fontSize: '1.35rem', marginBottom: '1rem' }}>
              <Users size={20} /> Prominent Personalities This Week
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
                        <Clock size={12} /> 2-Week Thread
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
                          src={item.comicImageUrl || item.imageUrl}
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

                  {/* Full Magazine-Style Storytelling Narrative Body */}
                  <div style={{ margin: '0 0 1.05rem', lineHeight: 1.72, fontSize: '0.98rem' }}>
                    {(item.storyBody || item.recapSummary || '')
                      .split(/\n{2,}/)
                      .map((p) => p.trim())
                      .filter(Boolean)
                      .map((para, pIdx) => (
                        <p key={pIdx} style={{ margin: '0 0 0.85rem' }}>
                          {para}
                        </p>
                      ))}
                  </div>

                  {/* Story Arc Breakdown: How It Started -> This Week -> Where It Stands */}
                  <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))', gap: '0.75rem', marginBottom: '0.9rem' }}>
                    {item.originContext && (
                      <div style={{ padding: '0.75rem', borderRadius: '10px', background: 'rgba(245, 158, 11, 0.08)' }}>
                        <div style={{ fontSize: '0.74rem', fontWeight: 700, textTransform: 'uppercase', color: '#f59e0b', marginBottom: '0.25rem' }}>
                          How It Started
                        </div>
                        <p style={{ margin: 0, fontSize: '0.85rem', lineHeight: 1.5 }}>{item.originContext}</p>
                      </div>
                    )}
                    {item.weeklyDevelopment && (
                      <div style={{ padding: '0.75rem', borderRadius: '10px', background: 'rgba(59, 130, 246, 0.08)' }}>
                        <div style={{ fontSize: '0.74rem', fontWeight: 700, textTransform: 'uppercase', color: '#3b82f6', marginBottom: '0.25rem' }}>
                          What Happened This Week
                        </div>
                        <p style={{ margin: 0, fontSize: '0.85rem', lineHeight: 1.5 }}>{item.weeklyDevelopment}</p>
                      </div>
                    )}
                    {item.currentOutcome && (
                      <div style={{ padding: '0.75rem', borderRadius: '10px', background: 'rgba(16, 185, 129, 0.08)' }}>
                        <div style={{ fontSize: '0.74rem', fontWeight: 700, textTransform: 'uppercase', color: '#10b981', marginBottom: '0.25rem' }}>
                          Where It Stands
                        </div>
                        <p style={{ margin: 0, fontSize: '0.85rem', lineHeight: 1.5 }}>{item.currentOutcome}</p>
                      </div>
                    )}
                  </div>

                  {/* Internal Links to Canonical Story Page, Multi-Source Cluster & Lead Coverage */}
                  <div style={{ display: 'flex', flexWrap: 'wrap', gap: '0.85rem', fontSize: '0.84rem' }}>
                    <Link to={`/recap/${recap.slug}/${item.slug || item.id}`} style={{ display: 'inline-flex', alignItems: 'center', gap: '0.3rem', fontWeight: 700, color: 'var(--accent-primary, #e11d48)' }}>
                      Read standalone story <ExternalLink size={13} />
                    </Link>
                    {item.storyClusterSlug && (
                      <Link to={`/story/${item.storyClusterSlug}`} style={{ display: 'inline-flex', alignItems: 'center', gap: '0.3rem', fontWeight: 600 }}>
                        Explore full multi-source coverage <ExternalLink size={13} />
                      </Link>
                    )}
                    {item.leadArticleSlug && (
                      <Link to={`/news/${item.leadArticleSlug}`} style={{ display: 'inline-flex', alignItems: 'center', gap: '0.3rem', color: 'var(--text-muted, #9ca3af)' }}>
                        Lead report summary <ExternalLink size={13} />
                      </Link>
                    )}
                  </div>
                </article>
              ))}
            </div>
          </section>
        ))}
      </main>
      <Footer />
    </div>
  );
}
