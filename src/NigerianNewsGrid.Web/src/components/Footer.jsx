import React from 'react';

export default function Footer({ onSelectCategory }) {
  const currentYear = new Date().getFullYear();

  return (
    <footer className="site-footer" role="contentinfo">
      <div className="app-container">
        <div className="footer-top">
          <div style={{ maxWidth: 420 }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: 10, marginBottom: 12 }}>
              <img src="/logo.png" alt="News Stand NG" style={{ width: 32, height: 32, borderRadius: 8 }} />
              <span style={{ fontSize: '1.2rem', fontWeight: 800, letterSpacing: '-0.02em' }}>
                NEWS STAND <span style={{ color: 'var(--emerald-bright)' }}>NG</span>
              </span>
            </div>
            <p style={{ fontSize: '0.86rem', color: 'var(--text-muted)', lineHeight: 1.6, marginBottom: 14 }}>
              A high-velocity national news aggregator delivering verified headlines, in-depth reports, and video broadcasts across Nigeria’s premier publishers and investigative desks.
            </p>
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8 }}>
              <a
                href="/download"
                style={{
                  display: 'inline-flex',
                  alignItems: 'center',
                  gap: 6,
                  padding: '6px 12px',
                  borderRadius: 8,
                  background: 'rgba(16, 185, 129, 0.12)',
                  border: '1px solid rgba(16, 185, 129, 0.3)',
                  color: 'var(--emerald-bright, #10b981)',
                  fontSize: '0.78rem',
                  fontWeight: 700,
                  textDecoration: 'none',
                }}
              >
                <span>📲 Get the App (Play Store · App Store · PC · Mac)</span>
              </a>
            </div>
          </div>

          <div>
            <div style={{ fontSize: '0.85rem', fontWeight: 700, color: 'var(--text-primary)', marginBottom: 12 }}>
              ORIGINALS &amp; BEATS
            </div>
            <div style={{ display: 'flex', flexDirection: 'column', gap: 8, fontSize: '0.84rem', color: 'var(--text-muted)' }}>
              <a
                href="/recap"
                style={{ color: 'var(--accent-primary, #e11d48)', textDecoration: 'none', fontWeight: 700 }}
              >
                Weekly News Recap (Original)
              </a>
              {['Politics', 'Business', 'Technology', 'Sports', 'Entertainment', 'Opinion'].map((cat) => (
                onSelectCategory ? (
                  <button
                    key={cat}
                    type="button"
                    onClick={() => onSelectCategory(cat)}
                    style={{ textAlign: 'left', color: 'inherit', transition: 'color 0.15s', background: 'none', border: 'none', padding: 0, cursor: 'pointer' }}
                    onMouseEnter={(e) => (e.currentTarget.style.color = 'var(--emerald-bright)')}
                    onMouseLeave={(e) => (e.currentTarget.style.color = 'inherit')}
                  >
                    {cat}
                  </button>
                ) : (
                  <a
                    key={cat}
                    href={`/category/${cat.toLowerCase()}`}
                    style={{ color: 'inherit', textDecoration: 'none' }}
                  >
                    {cat}
                  </a>
                )
              ))}
            </div>
          </div>

          <div>
            <div style={{ fontSize: '0.85rem', fontWeight: 700, color: 'var(--text-primary)', marginBottom: 12 }}>
              STANDARDS & TRUST
            </div>
            <div style={{ display: 'flex', flexDirection: 'column', gap: 8, fontSize: '0.84rem', color: 'var(--text-muted)' }}>
              <a href="/download" style={{ color: 'var(--emerald-bright, #10b981)', textDecoration: 'none', fontWeight: 600 }}>Download Mobile Apps</a>
              <a href="/about" style={{ color: 'inherit', textDecoration: 'none' }}>About News Stand NG</a>
              <a href="/editorial-policy" style={{ color: 'inherit', textDecoration: 'none' }}>Editorial Policy</a>
              <a href="/corrections" style={{ color: 'inherit', textDecoration: 'none' }}>Corrections & Retractions</a>
              <a href="/ai-disclosure" style={{ color: 'inherit', textDecoration: 'none' }}>AI & Automation Disclosure</a>
              <a href="/contact" style={{ color: 'inherit', textDecoration: 'none' }}>Contact & Newsrooms</a>
              <a href="/privacy" style={{ color: 'inherit', textDecoration: 'none' }}>Privacy Policy (NDPA)</a>
              <a href="/terms" style={{ color: 'inherit', textDecoration: 'none' }}>Terms & Fair Use</a>
            </div>
          </div>

          <div>
            <div style={{ fontSize: '0.85rem', fontWeight: 700, color: 'var(--text-primary)', marginBottom: 12 }}>
              SOURCES & COVERAGE
            </div>
            <p style={{ fontSize: '0.84rem', color: 'var(--text-muted)', maxWidth: 260, lineHeight: 1.6, marginBottom: 10 }}>
              Aggregating verified feeds from Punch, Vanguard, Premium Times, Daily Post, Channels TV, and Arise News.
            </p>
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8, fontSize: '0.78rem' }}>
              <a href="/source/punch" style={{ color: 'var(--brand-green, #10b981)', textDecoration: 'none' }}>Punch</a>
              <span style={{ color: 'var(--border-card)' }}>•</span>
              <a href="/source/vanguard" style={{ color: 'var(--brand-green, #10b981)', textDecoration: 'none' }}>Vanguard</a>
              <span style={{ color: 'var(--border-card)' }}>•</span>
              <a href="/source/premium-times" style={{ color: 'var(--brand-green, #10b981)', textDecoration: 'none' }}>Premium Times</a>
              <span style={{ color: 'var(--border-card)' }}>•</span>
              <a href="/source/channels-tv" style={{ color: 'var(--brand-green, #10b981)', textDecoration: 'none' }}>Channels TV</a>
            </div>
          </div>
        </div>

        <div className="footer-bottom">
          <div>
            © {currentYear} News Stand NG. All rights reserved.
          </div>
          <div style={{ display: 'flex', gap: 16 }}>
            <span>Verified RSS Ingestion</span>
            <span>·</span>
            <span>BM25 Full-Text Search</span>
            <span>·</span>
            <span>Lagos · Abuja · Port Harcourt</span>
          </div>
        </div>
      </div>
    </footer>
  );
}
