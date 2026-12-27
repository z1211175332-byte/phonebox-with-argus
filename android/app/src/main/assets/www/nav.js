// Pure navigation rules shared by the DOM gesture handler and Node tests. No DOM access here.
export const PAGE_COUNT = 2;
export const READING_PAGE = 0;
export const CONTROL_PAGE = 1;
export const HORIZONTAL_MIN_PX = 48;
export const VERTICAL_MIN_PX = 64;
export const GESTURE_MAX_MS = 800;

export function clampPage(page) {
  const n = Number.isInteger(page) ? page : 0;
  return Math.max(0, Math.min(PAGE_COUNT - 1, n));
}

/** A horizontal step never wraps: 0 -> 1 -> 1 and 1 -> 0 -> 0. */
export function nextPage(current, direction) {
  return clampPage(clampPage(current) + Math.sign(direction));
}

/** Only paired-computer neighbours exist; at the first/last computer a vertical swipe has no effect. */
export function nextPcIndex(activeIndex, direction, count) {
  if (!Number.isInteger(activeIndex) || activeIndex < 0 || activeIndex >= count || direction === 0) return null;
  const next = activeIndex + Math.sign(direction);
  return next >= 0 && next < count ? next : null;
}

/**
 * Decide a finished one-finger gesture. Swipe left goes to the next page, swipe up goes to the next computer.
 * `allowVertical` is false where the same drag belongs to a scroll region or an interactive control.
 */
export function decideSwipe({ dx, dy, dt, page, pcIndex = -1, pcCount = 0, allowVertical = true }) {
  const ax = Math.abs(dx);
  const ay = Math.abs(dy);
  if (![dx, dy, dt, page].every(Number.isFinite) || dt < 0 || dt > GESTURE_MAX_MS) return { type: 'none' };
  if (Math.max(ax, ay) < HORIZONTAL_MIN_PX) return { type: 'none' };
  if (ax > ay * 1.3) {
    const target = nextPage(page, dx < 0 ? 1 : -1);
    return target === page ? { type: 'none' } : { type: 'page', page: target };
  }
  if (allowVertical && ay >= VERTICAL_MIN_PX && ay > ax * 1.3) {
    const target = nextPcIndex(pcIndex, dy < 0 ? 1 : -1, pcCount);
    return target === null ? { type: 'none' } : { type: 'pc', index: target };
  }
  return { type: 'none' };
}
