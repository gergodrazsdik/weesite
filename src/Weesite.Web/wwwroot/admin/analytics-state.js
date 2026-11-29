// What the analytics page works out without the page (T-0228): the update line's time, and which
// of the report's tabs shows. Pure functions, no DOM, so `node --test` checks them
// (tests/scripts/); analytics.js renders what comes back.

/**
 * A clock for the update line, in the site's time zone and on its clock, as the admin shows every
 * time (U-05): 18:30:05 or 6:30:05 PM, with "UTC" after it when the site keeps UTC. A zone the
 * browser doesn't know shows UTC, and says so.
 * @param {string | undefined} zone The site's IANA time zone; none is UTC.
 * @param {boolean} twelve Whether the site's clock is the 12-hour one.
 * @returns {(at: Date) => string}
 */
export const updateClock = (zone, twelve) => {
  const options = { hour: twelve ? "numeric" : "2-digit", minute: "2-digit", second: "2-digit", hourCycle: twelve ? "h12" : "h23" };
  let shown = zone || "UTC";
  let clock;
  try {
    clock = new Intl.DateTimeFormat("en-US", { ...options, timeZone: shown });
  } catch {
    shown = "UTC";
    clock = new Intl.DateTimeFormat("en-US", { hour: "2-digit", minute: "2-digit", second: "2-digit", hourCycle: "h23", timeZone: shown });
  }
  return (at) => clock.format(at) + (shown === "UTC" ? " UTC" : "");
};

// Where the keys move in a tab list (ARIA tabs): the next or previous tab, round at the ends, and
// the first or the last.
const MOVES = {
  ArrowRight: (index) => index + 1,
  ArrowLeft: (index) => index - 1,
  Home: () => 0,
  End: (index, count) => count - 1,
};

/**
 * The tab a key moves to.
 * @param {number} index The focused tab.
 * @param {string} key The key pressed, as KeyboardEvent.key.
 * @param {number} count How many tabs there are.
 * @returns {number | null} null for a key that doesn't move
 */
export const tabAfter = (index, key, count) =>
  Object.hasOwn(MOVES, key) && count > 0 ? (MOVES[key](index, count) + count) % count : null;

/**
 * The tab that shows: the one chosen before, in this browser tab, or the first.
 * @param {string[]} ids The tabs' ids, in order.
 * @param {string | null} chosen The id chosen before, if any.
 * @returns {number}
 */
export const shownTab = (ids, chosen) => Math.max(0, ids.indexOf(chosen ?? ""));
