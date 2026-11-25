import React, { useEffect, useState } from 'react';
import { ADSTERRA_CONFIG, shouldServeLiveAds } from '../../config/adsterra';

/**
 * AdsterraBanner728x90 — Isolated 728x90 Desktop/Tablet Leaderboard Banner.
 *
 * Uses an isolated <iframe srcDoc> so window.atOptions never collides with
 * the 300x250 banner unit on the same page, locks exact 728x90 dimensions
 * for zero CLS, and only activates on viewports >= 768px so mobile layouts
 * never overflow or fire wasted impressions.
 */
export default function AdsterraBanner728x90({
  className = '',
  label = 'Advertisement',
}) {
  const { enabled, key, scriptUrl, width, height } = ADSTERRA_CONFIG.banner728x90;
  const [canRenderDesktop, setCanRenderDesktop] = useState(false);

  useEffect(() => {
    if (typeof window === 'undefined') return;
    const mq = window.matchMedia('(min-width: 768px)');
    const update = () => setCanRenderDesktop(mq.matches);
    update();
    mq.addEventListener('change', update);
    return () => mq.removeEventListener('change', update);
  }, []);

  if (!enabled) return null;

  const liveAds = canRenderDesktop && shouldServeLiveAds();

  const srcDoc = `<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <style>
    html, body {
      margin: 0;
      padding: 0;
      width: ${width}px;
      height: ${height}px;
      overflow: hidden;
      background: transparent;
      display: flex;
      align-items: center;
      justify-content: center;
    }
  </style>
</head>
<body>
  <script type="text/javascript">
    atOptions = {
      'key' : '${key}',
      'format' : 'iframe',
      'height' : ${height},
      'width' : ${width},
      'params' : {}
    };
  </script>
  <script type="text/javascript" data-cfasync="false" src="${scriptUrl}"></script>
</body>
</html>`;

  return (
    <div className={`adsterra-leaderboard-wrap app-container ${className}`.trim()}>
      <aside
        className="adsterra-banner-slot adsterra-leaderboard-slot"
        aria-label={label}
      >
        <div className="adsterra-slot-header">
          <span className="adsterra-label">{label}</span>
        </div>

        <div
          className="adsterra-banner-frame-wrap"
          style={{ width: `${width}px`, height: `${height}px` }}
        >
          {liveAds ? (
            <iframe
              title="Sponsored Leaderboard Advertisement"
              srcDoc={srcDoc}
              width={width}
              height={height}
              frameBorder="0"
              scrolling="no"
              sandbox="allow-scripts allow-popups allow-popups-to-escape-sandbox allow-same-origin allow-top-navigation-by-user-activation"
              style={{
                width: `${width}px`,
                height: `${height}px`,
                border: 0,
                overflow: 'hidden',
                display: 'block',
              }}
            />
          ) : (
            <div
              className="adsterra-dev-placeholder"
              style={{ width: `${width}px`, height: `${height}px` }}
            >
              <span className="adsterra-dev-tag">Adsterra 728×90 Leaderboard</span>
              <span className="adsterra-dev-sub">
                {canRenderDesktop
                  ? 'Dev preview (live ads active in production)'
                  : 'Loading advertisement…'}
              </span>
            </div>
          )}
        </div>
      </aside>
    </div>
  );
}
