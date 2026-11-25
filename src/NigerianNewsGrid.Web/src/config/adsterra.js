/**
 * Centralized Adsterra Ad Unit Configuration & Policy Guardrails
 *
 * Units provisioned from Adsterra Publisher Dashboard (News Stand NG):
 *  - Native Banner 1x1 (single-instance per active route due to fixed container ID)
 *  - Banner 300x250 Medium Rectangle (isolated via iframe srcDoc to prevent window.atOptions collisions)
 *  - Banner 728x90 Leaderboard (desktop/tablet, isolated via iframe srcDoc)
 *  - Smartlink / Direct Link (strictly labeled Sponsored, rel="sponsored noopener noreferrer")
 */

export const ADSTERRA_CONFIG = {
  nativeBanner: {
    enabled: true,
    scriptUrl: 'https://bauval.org/21/3f0618b1004911353e59b621864cac9e',
    containerId: 'container-3f0618b1004911353e59b621864cac9e',
  },
  banner300x250: {
    enabled: true,
    key: 'a8d9e38629e24cc0c80c87fef5e9293c',
    scriptUrl: 'https://bauval.org/22/a8d9e38629e24cc0c80c87fef5e9293c',
    width: 300,
    height: 250,
  },
  banner728x90: {
    enabled: true,
    key: '362ca6bc7bb777089eda09a08b7ec896',
    scriptUrl: 'https://bauval.org/22/362ca6bc7bb777089eda09a08b7ec896',
    width: 728,
    height: 90,
  },
  smartlink: {
    enabled: true,
    url: 'https://araplhn.org/4/cd2a0fc1c7ae688f0b4392892daedf5d',
  },
};

/**
 * Trust, legal, and utility routes where NO programmatic ads or pop-unders may execute.
 * Preserves Google E-E-A-T signals and reader goodwill.
 */
export const AD_EXCLUDED_ROUTE_PREFIXES = [
  '/about',
  '/editorial-policy',
  '/corrections',
  '/contact',
  '/privacy',
  '/terms',
  '/ai-disclosure',
  '/download',
  '/apps',
];

export function isAdExcludedRoute(pathname = '', search = '') {
  const normalizedPath = (pathname || '').toLowerCase();
  if (AD_EXCLUDED_ROUTE_PREFIXES.some((prefix) => normalizedPath === prefix || normalizedPath.startsWith(`${prefix}/`))) {
    return true;
  }

  // Never show ads on the Saved / Bookmarks view
  if (search) {
    const params = new URLSearchParams(search);
    const tab = (params.get('tab') || '').toLowerCase();
    if (tab === 'saved' || tab === 'bookmarks') {
      return true;
    }
  }

  return false;
}

/**
 * In local development, render lightweight placeholders instead of live Adsterra scripts
 * unless VITE_ENABLE_ADSTERRA_IN_DEV="true" is explicitly set, protecting against invalid traffic flags.
 */
export function shouldServeLiveAds() {
  if (typeof window === 'undefined') return false;
  if (import.meta.env.DEV && import.meta.env.VITE_ENABLE_ADSTERRA_IN_DEV !== 'true') {
    return false;
  }
  return true;
}
