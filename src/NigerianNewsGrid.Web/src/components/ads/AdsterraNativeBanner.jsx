import React, { useEffect, useRef, useState } from 'react';
import { ADSTERRA_CONFIG, shouldServeLiveAds } from '../../config/adsterra';

/**
 * AdsterraNativeBanner — Single-instance Native Banner 1x1 component.
 *
 * IMPORTANT: Adsterra Native Banner targets a fixed container ID
 * (#container-3f0618b1004911353e59b621864cac9e). Only mount ONE instance per
 * active route. Supports both grid card variant ("card") and wide section
 * variant ("section"), with reserved min-height to maintain CLS < 0.05.
 */
export default function AdsterraNativeBanner({
  variant = 'section', // 'card' (inside .buletin-cards-grid) | 'section' (standalone)
  className = '',
  label = 'Advertisement',
}) {
  const { enabled, scriptUrl, containerId } = ADSTERRA_CONFIG.nativeBanner;
  const hostRef = useRef(null);
  const [mounted, setMounted] = useState(false);
  const [isVisible, setIsVisible] = useState(false);

  useEffect(() => {
    setMounted(true);
  }, []);

  // Lazy-activate when approaching viewport to protect mobile LCP
  useEffect(() => {
    if (!mounted || isVisible) return;
    const node = hostRef.current;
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
      { rootMargin: '250px 0px' }
    );

    observer.observe(node);
    return () => observer.disconnect();
  }, [mounted, isVisible]);

  // Inject Adsterra native script cleanly on client mount & clean up on unmount
  useEffect(() => {
    if (!enabled || !mounted || !isVisible || !shouldServeLiveAds()) return;
    const host = hostRef.current;
    if (!host) return;

    const container = host.querySelector(`#${containerId}`);
    if (!container) return;

    // Clear any stale DOM left from a prior mount before injecting script
    container.innerHTML = '';

    const script = document.createElement('script');
    script.async = true;
    script.setAttribute('data-cfasync', 'false');
    script.src = scriptUrl;
    host.appendChild(script);

    return () => {
      if (script.parentNode) {
        script.parentNode.removeChild(script);
      }
      if (container) {
        container.innerHTML = '';
      }
    };
  }, [enabled, mounted, isVisible, scriptUrl, containerId]);

  if (!enabled) return null;

  const isCard = variant === 'card';
  const liveAds = mounted && shouldServeLiveAds();

  return (
    <aside
      ref={hostRef}
      className={`${isCard ? 'buletin-card adsterra-native-card' : 'adsterra-native-section'} ${className}`.trim()}
      aria-label={label}
    >
      <div className="adsterra-slot-header">
        <span className="adsterra-label">{label}</span>
      </div>

      <div className="adsterra-native-body">
        <div id={containerId} className="adsterra-native-container" />
        {!liveAds && (
          <div className="adsterra-dev-placeholder adsterra-dev-native">
            <span className="adsterra-dev-tag">Adsterra Native 1×1</span>
            <span className="adsterra-dev-sub">
              {mounted ? 'Dev preview (live native unit active in production)' : 'Loading sponsored recommendation…'}
            </span>
          </div>
        )}
      </div>

      <div className="adsterra-native-footer">
        <span>Sponsored Content · News Stand NG Network</span>
      </div>
    </aside>
  );
}
