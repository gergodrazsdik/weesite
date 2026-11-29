// The menu editor's rows as values (T-0223): which rows hold an item, where Move up and Move down
// go, and the labels the preview shows. Pure functions, no DOM, so `node --test` checks them
// (tests/scripts/); <ws-menu-editor> reads the rows' fields into them.

/**
 * Whether a row has an item: a label, a target or an address typed (not one a target shows, in
 * its disabled field). Empty rows are for new items; saving drops them.
 * @param {{ label?: string, target?: string, address?: string, addressDisabled?: boolean }} row
 * @returns {boolean}
 */
export const hasItem = ({ label, target, address, addressDisabled }) =>
  (label?.trim() ?? "") !== "" || (target ?? "") !== "" || (!addressDisabled && (address?.trim() ?? "") !== "");

/**
 * The next item up (step -1) or down (step 1) from the row at index, past empty rows.
 * @param {boolean[]} items whether each row, in order, has an item
 * @param {number} index
 * @param {number} step
 * @returns {number} its index, or -1 when there's none
 */
export const nextItem = (items, index, step) => {
  for (let i = index + step; i >= 0 && i < items.length; i += step) {
    if (items[i]) {
      return i;
    }
  }
  return -1;
};

/**
 * The labels the preview shows, in the rows' order, as the header will: trimmed, empty ones left out.
 * @param {(string | undefined)[]} labels
 * @returns {string[]}
 */
export const previewLabels = (labels) => labels.map((label) => label?.trim() ?? "").filter(Boolean);
