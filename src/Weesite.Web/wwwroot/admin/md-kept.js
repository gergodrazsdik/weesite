// The rules of the Markdown editor's kept copy (md-autosave.js) that need no page: when the copy is
// written, and whether the page a save led to drops it.

/**
 * Calls fn once calls stop for ms milliseconds. flush() makes a waiting call now, as leaving the
 * page does (F-0329), and cancel() drops it.
 * @template {unknown[]} A
 * @param {(...args: A) => void} fn
 * @param {number} ms
 */
export const debounce = (fn, ms) => {
  let timer;
  let waiting = null;
  const run = () => {
    clearTimeout(timer);
    const args = waiting;
    waiting = null;
    if (args) {
      fn(...args);
    }
  };
  /** @param {A} args */
  const call = (...args) => {
    clearTimeout(timer);
    waiting = args;
    timer = setTimeout(run, ms);
  };
  call.flush = run;
  call.cancel = () => {
    clearTimeout(timer);
    waiting = null;
  };
  return call;
};

/**
 * Whether the page a save led to drops the copy kept for the item. What was kept before the save
 * is what was saved: a copy at another version, or one the save's submit marked, even when the save
 * changed nothing and the version stayed (F-0330). A copy written since, at the saved version and
 * unmarked, stays: a reload of that address mustn't lose it (F-0110).
 * @param {{ etag?: string, submitted?: boolean } | null | undefined} stored The kept copy.
 * @param {string} etag The version the page holds.
 */
export const dropAfterSave = (stored, etag) => Boolean(stored) && (stored.etag !== etag || stored.submitted === true);
