/**
 * Deterministic 3-Column Web Feed Slot Composer.
 *
 * Mirrors the backend / mobile 1-based TargetPosition contract (special tier 1..3,
 * organic editorial buffer at 4, standard in-feed tier 5..30) while preventing:
 *  - Multi-sponsor splice drift or same-row collisions in a 3-column desktop grid
 *  - Non-in-feed campaigns (HeroSpotlight, PartnerShelf, InArticle_*) leaking into the grid
 *  - Adsterra Native Banner and PWA Install Card collisions with sponsors
 *  - Ragged trailing orphan rows when more pages are available
 */

const MIN_STANDARD_SLOT = 5;
const MAX_STANDARD_SLOT = 30;
const RESERVED_ORGANIC_BUFFER_SLOT = 4;
const DEFAULT_COLUMNS = 3;
// Enforce at least one full row of separation between standard in-feed sponsored cards (>= slot 5)
const MIN_SPONSOR_ROW_SEPARATION = 3;

function isValidSponsorSlot(slot) {
  return (slot >= 1 && slot <= 3) || (slot >= MIN_STANDARD_SLOT && slot <= MAX_STANDARD_SLOT);
}

function getRowIndex(slot, columns) {
  return Math.floor((slot - 1) / columns);
}

function isWebInFeedSponsor(campaign) {
  if (!campaign || !campaign.isSponsored) return false;
  const zone = (campaign.placementZone || 'MainPage_InFeed').trim();
  if (zone && zone !== 'MainPage_InFeed') return false;

  const platform = (campaign.targetPlatform || 'All').trim().toLowerCase();
  if (platform && platform !== 'all' && platform !== 'web') return false;

  return true;
}

function sortSponsoredCampaigns(campaigns) {
  return [...campaigns].sort((a, b) => {
    const pinDiff = (b.isPinned ? 1 : 0) - (a.isPinned ? 1 : 0);
    if (pinDiff !== 0) return pinDiff;

    const weightDiff = (Number(b.priorityWeight) || 1) - (Number(a.priorityWeight) || 1);
    if (weightDiff !== 0) return weightDiff;

    const posA = a.targetPosition && a.targetPosition > 0 ? a.targetPosition : 3;
    const posB = b.targetPosition && b.targetPosition > 0 ? b.targetPosition : 3;
    if (posA !== posB) return posA - posB;

    const timeA = a.publishedAt ? new Date(a.publishedAt).getTime() : 0;
    const timeB = b.publishedAt ? new Date(b.publishedAt).getTime() : 0;
    return timeB - timeA;
  });
}

function hasSponsorConflict(occupiedSponsorSlots, candidateSlot, columns) {
  if (occupiedSponsorSlots.has(candidateSlot)) return true;
  if (candidateSlot <= 3) return false;

  const candidateRow = getRowIndex(candidateSlot, columns);
  for (const occupied of occupiedSponsorSlots) {
    if (occupied <= 3) continue;
    // Never place two standard in-feed sponsors in the same row or closer than 3 slots apart
    if (getRowIndex(occupied, columns) === candidateRow) return true;
    if (Math.abs(occupied - candidateSlot) < MIN_SPONSOR_ROW_SEPARATION) return true;
  }
  return false;
}

function findAvailableSponsorSlot(occupiedSponsorSlots, requestedSlot, columns) {
  let slot = Number.isFinite(requestedSlot) ? Math.trunc(requestedSlot) : 3;
  if (!isValidSponsorSlot(slot)) {
    slot = slot < MIN_STANDARD_SLOT ? 1 : MAX_STANDARD_SLOT;
  }

  // Special placement tier (Row 1: slots 1, 2, 3)
  if (slot <= 3) {
    for (let s = slot; s <= 3; s++) {
      if (!occupiedSponsorSlots.has(s)) return s;
    }
    // Row 1 full -> bump to standard tier starting at 5 (preserving organic buffer #4)
    slot = MIN_STANDARD_SLOT;
  }

  // Standard tier (slots 5..30) respecting row separation
  for (let s = slot; s <= MAX_STANDARD_SLOT; s++) {
    if (s === RESERVED_ORGANIC_BUFFER_SLOT) continue;
    if (!hasSponsorConflict(occupiedSponsorSlots, s, columns)) return s;
  }

  // Fallback: any unoccupied standard slot if inventory is dense
  for (let s = MIN_STANDARD_SLOT; s <= MAX_STANDARD_SLOT; s++) {
    if (s === RESERVED_ORGANIC_BUFFER_SLOT) continue;
    if (!occupiedSponsorSlots.has(s)) return s;
  }

  return null;
}

/**
 * Finds the cleanest Column-3 (right-edge) slot for an auxiliary promo card (Adsterra / PWA)
 * that never collides with a direct sponsor or another promo card in the same row.
 */
function findAuxiliaryCardSlot(placedMap, preferredSlots, maxSlot, columns) {
  const occupiedRows = new Set();
  for (const slot of placedMap.keys()) {
    occupiedRows.add(getRowIndex(slot, columns));
  }

  // Pass 1: Preferred slots in a row with no existing sponsor/promo
  for (const candidate of preferredSlots) {
    if (candidate > maxSlot) continue;
    if (!placedMap.has(candidate) && !occupiedRows.has(getRowIndex(candidate, columns))) {
      return candidate;
    }
  }

  // Pass 2: Any preferred slot that is simply unoccupied
  for (const candidate of preferredSlots) {
    if (candidate > maxSlot) continue;
    if (!placedMap.has(candidate)) {
      return candidate;
    }
  }

  // Pass 3: Next available right-edge (column 3) slot after Row 1
  for (let s = columns * 2; s <= maxSlot; s += columns) {
    if (!placedMap.has(s)) return s;
  }

  return null;
}

/**
 * Composes the ordered list of grid entries for `.buletin-cards-grid`.
 *
 * Each entry has shape:
 *  - `{ type: 'article', key: string, article: object, slot: number }`
 *  - `{ type: 'adsterra', key: 'adsterra-infeed-card', slot: number }`
 *  - `{ type: 'pwa', key: 'pwa-infeed-card', slot: number }`
 */
export function composeWebFeed({
  organicStories = [],
  sponsoredStories = [],
  showPwaCard = false,
  showAdsterra = false,
  columns = DEFAULT_COLUMNS,
  trimTrailingOrphans = false,
} = {}) {
  const seenIds = new Set();
  const pureOrganic = [];

  for (const story of organicStories) {
    if (!story || !story.id || story.isSponsored || seenIds.has(story.id)) continue;
    seenIds.add(story.id);
    pureOrganic.push(story);
  }

  if (pureOrganic.length === 0 && (!sponsoredStories || sponsoredStories.length === 0)) {
    return [];
  }

  const placedMap = new Map();
  const occupiedSponsorSlots = new Set();

  // 1. Resolve in-feed sponsored placements deterministically
  const eligibleSponsors = sortSponsoredCampaigns(
    (sponsoredStories || []).filter((s) => isWebInFeedSponsor(s) && !seenIds.has(s.id))
  );

  for (const sponsor of eligibleSponsors) {
    const requestedSlot =
      sponsor.targetPosition && sponsor.targetPosition > 0
        ? sponsor.targetPosition
        : (sponsor.isPinned ? 1 : 3);
    const assignedSlot = findAvailableSponsorSlot(occupiedSponsorSlots, requestedSlot, columns);
    if (assignedSlot !== null) {
      occupiedSponsorSlots.add(assignedSlot);
      placedMap.set(assignedSlot, {
        type: 'article',
        key: sponsor.id,
        article: sponsor,
        slot: assignedSlot,
      });
    }
  }

  const estimatedTotal = pureOrganic.length + placedMap.size + (showAdsterra ? 1 : 0) + (showPwaCard ? 1 : 0);

  // 2. Place Adsterra Native 1x1 Card cleanly at Row 2 Col 3 (slot #6) or Row 3 Col 3 (slot #9)
  if (showAdsterra && pureOrganic.length >= 5) {
    const adSlot = findAuxiliaryCardSlot(placedMap, [6, 9, 12, 15], estimatedTotal, columns);
    if (adSlot !== null) {
      placedMap.set(adSlot, {
        type: 'adsterra',
        key: 'adsterra-infeed-card',
        slot: adSlot,
      });
    }
  }

  // 3. Place PWA Install Feed Card cleanly at Row 3 Col 3 (slot #9) or Row 4 Col 3 (slot #12)
  if (showPwaCard && pureOrganic.length >= 4) {
    const pwaSlot = findAuxiliaryCardSlot(placedMap, [9, 12, 6, 15], estimatedTotal, columns);
    if (pwaSlot !== null) {
      placedMap.set(pwaSlot, {
        type: 'pwa',
        key: 'pwa-infeed-card',
        slot: pwaSlot,
      });
    }
  }

  // 4. Merge placed slots and organic stream into 1-based sequence
  const result = [];
  let organicIdx = 0;
  let currentSlot = 1;
  const totalExpected = pureOrganic.length + placedMap.size;

  while (result.length < totalExpected) {
    if (placedMap.has(currentSlot)) {
      result.push(placedMap.get(currentSlot));
    } else if (organicIdx < pureOrganic.length) {
      const story = pureOrganic[organicIdx++];
      result.push({
        type: 'article',
        key: story.id,
        article: story,
        slot: currentSlot,
      });
    } else {
      break;
    }
    currentSlot++;
  }

  // Append any remaining organic stories
  while (organicIdx < pureOrganic.length) {
    const story = pureOrganic[organicIdx++];
    result.push({
      type: 'article',
      key: story.id,
      article: story,
      slot: currentSlot++,
    });
  }

  // 5. Trim 1-2 trailing organic cards when more pages exist so 3-col desktop rows finish evenly
  if (trimTrailingOrphans && columns > 1 && result.length > columns) {
    let remainder = result.length % columns;
    while (remainder > 0 && result.length > columns) {
      const last = result[result.length - 1];
      if (last.type === 'article' && !last.article?.isSponsored) {
        result.pop();
        remainder--;
      } else {
        break;
      }
    }
  }

  return result;
}

/**
 * Formats a 1-based flat feed position into its 3-column desktop Row / Column label.
 */
export function getGridCoordinates(position, columns = DEFAULT_COLUMNS) {
  const safePos = Math.max(1, Math.trunc(position || 1));
  return {
    row: Math.floor((safePos - 1) / columns) + 1,
    col: ((safePos - 1) % columns) + 1,
  };
}
