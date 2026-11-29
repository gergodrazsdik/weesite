// The menu editor's rows as values (T-0223): which rows hold an item, where Move up and Move down
// go, how a row moves by button or drag, the labels the preview shows and what an address field
// shows for its target. Pure functions, no DOM, so `node --test` checks them (tests/scripts/);
// <ws-menu-editor> reads the rows' fields into them and renders what comes back (T-0228).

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

/**
 * The rows with the one at `from` moved to `to`, the others in their order. Move up puts a row
 * before the item it passes and Move down after it: either way it lands at that item's index.
 * @template T
 * @param {T[]} rows
 * @param {number} from
 * @param {number} to
 * @returns {T[]} a new array
 */
export const moved = (rows, from, to) => {
  const order = [...rows];
  const [row] = order.splice(from, 1);
  order.splice(to, 0, row);
  return order;
};

/**
 * Where a dragged row goes when it's over another: before that row when the pointer is above its
 * middle, after it otherwise.
 * @param {number} from the dragged row's index
 * @param {number} over the index of the row it's over
 * @param {boolean} before whether the pointer is above that row's middle
 * @returns {number} the index to move it to, for moved()
 */
export const dropIndex = (from, over, before) => {
  const at = before ? over : over + 1;
  return from < at ? at - 1 : at;
};

/**
 * What a row's address field shows for its target (T-0156). An address is typed only when the
 * item goes to neither the blog, the contact form nor a page (target "", "The address below");
 * otherwise the field is disabled and shows where that goes, and what was typed is kept, to come
 * back when the row goes back to "The address below".
 * @param {{ target: string, chosen?: string, address: string, disabled: boolean, typed: string }} row
 *   the target, the address its option gives, the field's value and whether it's disabled, and
 *   what was typed before
 * @returns {{ value: string, disabled: boolean, placeholder: string, typed: string }}
 */
export const addressField = ({ target, chosen, address, disabled, typed }) =>
  target === ""
    ? { value: disabled ? typed : address, disabled: false, placeholder: "/tags", typed }
    : { value: chosen ?? "", disabled: true, placeholder: "", typed: disabled ? typed : address };
