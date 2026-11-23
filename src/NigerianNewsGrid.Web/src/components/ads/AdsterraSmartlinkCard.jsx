import React from 'react';
import { ExternalLink, Sparkles } from 'lucide-react';
import { ADSTERRA_CONFIG } from '../../config/adsterra';

/**
 * AdsterraSmartlinkCard — Transparently labeled Sponsored Partner CTA using Adsterra Smartlink.
 *
 * Strictly enforces:
 *  - Visible "Sponsored" disclosure pill
 *  - target="_blank" rel="sponsored noopener noreferrer"
 *  - Zero layout shift and zero third-party script overhead
 */
export default function AdsterraSmartlinkCard({
  title = 'Discover Featured Partner Offers',
  description = 'Explore curated deals, financial tools, and trending services tailored for Nigerian readers.',
  ctaText = 'Explore Partner Offer',
  compact = false,
  className = '',
}) {
  const { enabled, url } = ADSTERRA_CONFIG.smartlink;
  if (!enabled || !url) return null;

  return (
    <aside
      className={`adsterra-smartlink-card ${compact ? 'compact' : ''} ${className}`.trim()}
      aria-label="Sponsored Partner Offer"
    >
      <div className="adsterra-smartlink-top">
        <span className="adsterra-smartlink-badge">
          <Sparkles size={12} />
          <span>Sponsored</span>
        </span>
        <span className="adsterra-smartlink-disclosure">Partner Offer</span>
      </div>

      <div className="adsterra-smartlink-body">
        <div className="adsterra-smartlink-text">
          <h4 className="adsterra-smartlink-title">{title}</h4>
          {!compact && <p className="adsterra-smartlink-desc">{description}</p>}
        </div>

        <a
          href={url}
          target="_blank"
          rel="sponsored noopener noreferrer"
          className="adsterra-smartlink-cta"
        >
          <span>{ctaText}</span>
          <ExternalLink size={14} />
        </a>
      </div>
    </aside>
  );
}
