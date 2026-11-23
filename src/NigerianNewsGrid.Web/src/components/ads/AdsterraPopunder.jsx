import React, { useEffect } from 'react';
import { useLocation } from 'react-router';
import { ADSTERRA_CONFIG, isAdExcludedRoute, shouldServeLiveAds } from '../../config/adsterra';

const POPUNDER_SCRIPT_ID = 'adsterra-popunder-script';

/**
 * AdsterraPopunder — Global deferred Pop-under loader.
 *
 * Mounted once in app/root.jsx:
 *  - Skips execution on E-E-A-T trust/legal pages (/about, /privacy, /editorial-policy, etc.)
 *    and Saved bookmarks view.
 *  - Defers injection via requestIdleCallback (fallback 2.5s timeout) so it never blocks
 *    Largest Contentful Paint (LCP) or React hydration.
 *  - Never duplicates the script tag across SPA navigations.
 */
export default function AdsterraPopunder() {
  const location = useLocation();
  const { enabled, scriptUrl } = ADSTERRA_CONFIG.popunder;

  useEffect(() => {
    if (!enabled || !shouldServeLiveAds()) return;

    const excluded = isAdExcludedRoute(location.pathname, location.search);
    const existing = document.getElementById(POPUNDER_SCRIPT_ID);

    if (excluded) {
      return;
    }

    if (existing) {
      return;
    }

    let cancelled = false;
    let idleId = null;
    let timeoutId = null;

    const injectScript = () => {
      if (cancelled || document.getElementById(POPUNDER_SCRIPT_ID)) return;
      const script = document.createElement('script');
      script.id = POPUNDER_SCRIPT_ID;
      script.async = true;
      script.setAttribute('data-cfasync', 'false');
      script.src = scriptUrl;
      document.head.appendChild(script);
    };

    if (typeof window.requestIdleCallback === 'function') {
      idleId = window.requestIdleCallback(injectScript, { timeout: 3000 });
    } else {
      timeoutId = window.setTimeout(injectScript, 2500);
    }

    return () => {
      cancelled = true;
      if (idleId !== null && typeof window.cancelIdleCallback === 'function') {
        window.cancelIdleCallback(idleId);
      }
      if (timeoutId !== null) {
        window.clearTimeout(timeoutId);
      }
    };
  }, [enabled, scriptUrl, location.pathname, location.search]);

  return null;
}
