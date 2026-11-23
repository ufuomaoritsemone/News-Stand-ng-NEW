import React, { useEffect, useRef, useState } from 'react';
import { ADSTERRA_CONFIG, shouldServeLiveAds } from '../../config/adsterra';

/**
 * AdsterraBanner300x250 — Isolated 300x250 Medium Rectangle Banner.
 *
 * Uses an isolated <iframe srcDoc> so window.atOptions never collides across
 * React Router SPA navigations or future banner units, while locking exact
 * 300x250 dimensions to guarantee zero Cumulative Layout Shift (CLS = 0).
 */
export default function AdsterraBanner300x250({
  className = '',
  label = 'Advertisement',
  lazy = true,
}) {
  const { enabled, key, scriptUrl, width, height } = ADSTERRA_CONFIG.banner300x250;
  const containerRef = useRef(null);
  const [isVisible, setIsVisible] = useState(!lazy);
  const [mounted, setMounted] = useState(false);

  useEffect(() => {
    setMounted(true);
  }, []);

  useEffect(() => {
    if (!lazy || isVisible || !mounted) return;
    const node = containerRef.current;
    if (!node || typeof IntersectionObserver === 'undefined') {
      setIsVisible(true);
      return;
    }

    const observer = new IntersectionObserver(
      (entries) => {
        if (entries.some((entry) => entry.isIntersecting)) {
          setIsVisible(true);
          observer.disconnect();
        }
      },
      { rootMargin: '200px 0px' }
    );

    observer.observe(node);
    return () => observer.disconnect();
  }, [lazy, isVisible, mounted]);

  if (!enabled) return null;

  const liveAds = mounted && shouldServeLiveAds();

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
  <script type="text/javascript" src="${scriptUrl}"></script>
</body>
</html>`;

  return (
    <aside
      ref={containerRef}
      className={`adsterra-banner-slot ${className}`.trim()}
      aria-label={label}
    >
      <div className="adsterra-slot-header">
        <span className="adsterra-label">{label}</span>
      </div>

      <div
        className="adsterra-banner-frame-wrap"
        style={{ width: `${width}px`, height: `${height}px` }}
      >
        {liveAds && isVisible ? (
          <iframe
            title="Sponsored Advertisement"
            srcDoc={srcDoc}
            width={width}
            height={height}
            frameBorder="0"
            scrolling="no"
            loading="lazy"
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
          <div className="adsterra-dev-placeholder" style={{ width: `${width}px`, height: `${height}px` }}>
            <span className="adsterra-dev-tag">Adsterra 300×250</span>
            <span className="adsterra-dev-sub">
              {mounted ? 'Dev preview (live ads active in production)' : 'Loading advertisement…'}
            </span>
          </div>
        )}
      </div>
    </aside>
  );
}
