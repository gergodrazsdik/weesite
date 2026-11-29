// What the Markdown editor's toolbar does to the text (T-0223), without the textarea: each edit
// says which part of the text to replace, with what, and what to select afterwards, so
// <ws-md-editor> applies it and `node --test` checks it (tests/scripts/). Also the word count.

/**
 * An edit: replace text from start to end with text, then select from from to to (both in the
 * edited text).
 * @typedef {{ text: string, start: number, end: number, from: number, to: number }} Edit
 */

/**
 * What a toolbar action does to the selection from start to end of value: wraps it (or the
 * action's placeholder) in its marks, prefixes its lines, puts a block on lines of its own, or,
 * pressed again on marked text, takes the marks off.
 * @param {{ before?: string, after?: string, line?: string, numbered?: boolean, block?: string | ((selected: string) => string), select?: string, selectAfter?: string, placeholder?: string }} action
 * @param {string} value
 * @param {number} start
 * @param {number} end
 * @returns {Edit}
 */
export function markdownEdit(action, value, start, end) {
  const selected = value.slice(start, end) || action.placeholder;
  if (action.block) {
    // A block on lines of its own, with a blank line before and after where there's text.
    const before = value.slice(0, start);
    const after = value.slice(end);
    const lead = before === "" || before.endsWith("\n\n") ? "" : before.endsWith("\n") ? "\n" : "\n\n";
    const trail = after === "" || after.startsWith("\n\n") ? "" : after.startsWith("\n") ? "\n" : "\n\n";
    // A function block wraps the selection, such as code into a fence.
    const block = typeof action.block === "function" ? action.block(value.slice(start, end)) : action.block;
    const text = lead + block + trail;
    const at = action.select ? text.indexOf(action.select) : text.length - trail.length;
    return { text, start, end, from: start + at, to: start + (action.select ? at + action.select.length : at) };
  }
  if (action.numbered) {
    const lineStart = value.lastIndexOf("\n", start - 1) + 1;
    const block = value.slice(lineStart, end) || action.placeholder;
    const text = block.split("\n").map((line, i) => `${i + 1}. ${line}`).join("\n");
    return { text, start: lineStart, end: Math.max(end, lineStart), from: lineStart + 3, to: lineStart + text.length };
  }
  if (action.line) {
    const lineStart = value.lastIndexOf("\n", start - 1) + 1;
    const block = value.slice(lineStart, end) || action.placeholder;
    const text = block.split("\n").map((line) => action.line + line).join("\n");
    return { text, start: lineStart, end: Math.max(end, lineStart), from: lineStart + action.line.length, to: lineStart + text.length };
  }
  // Bold, italic and code toggle: pressed again on marked text, they take the marks off (F-0091 L3).
  const off = action.before !== "[" ? unwrap(action, value, start, end) : null;
  if (off) {
    return off;
  }
  const text = action.before + selected + action.after;
  let from = start + action.before.length;
  let to = from + selected.length;
  if (action.selectAfter && start !== end) {
    // A link around chosen text: the address is what's left to type.
    from = start + action.before.length + selected.length + action.after.indexOf(action.selectAfter);
    to = from + action.selectAfter.length;
  }
  return { text, start, end, from, to };
}

/**
 * Takes the action's marks off the selection when they're around it (outside or inside), as a
 * second press of Bold does.
 * @returns {Edit | null} null when the marks aren't there
 */
function unwrap(action, value, start, end) {
  const { before, after } = action;
  const selected = value.slice(start, end);
  let from;
  let to;
  let inner;
  if (value.slice(start - before.length, start) === before && value.slice(end, end + after.length) === after) {
    [from, to, inner] = [start - before.length, end + after.length, selected];
  } else if (selected.length >= before.length + after.length && selected.startsWith(before) && selected.endsWith(after)) {
    [from, to, inner] = [start, end, selected.slice(before.length, selected.length - after.length)];
  } else {
    return null;
  }
  // "**" around "*x*" isn't italic's "_", but "*" inside "**" would be: only exact marks count.
  if (before === "_" && (value[from - 1] === "_" || value[to] === "_")) {
    return null;
  }
  return { text: inner, start: from, end: to, from, to: from + inner.length };
}

// The words of a Markdown text when no preview brings the site's count (F-0224): offline,
// previewing too often or too much, or without a preview. The site counts the words of the plain
// text (MarkdownRenderer.WordsIn); this comes close: link and image addresses, image placements,
// HTML tags, table pipes and the marks of headings, quotes, lists, emphasis and code are left out.
export const countWords = (markdown) =>
  markdown
    .replace(/!?\[([^\]]*)\]\([^)]*\)(\{[^}]*\})?/gu, "$1")
    .replace(/<\/?[a-z][^>]*>/giu, " ")
    .replace(/^\s{0,3}(?:#{1,6}\s|>\s?|[-*+]\s|\d+[.)]\s|(?:`{3,}|~{3,}).*$)/gmu, "")
    .replace(/^\s*\|?\s*:?-{3,}:?\s*(?:\|\s*:?-{3,}:?\s*)*\|?\s*$/gmu, "")
    .replace(/[|*`~]+/gu, " ")
    .replace(/(?<![\p{L}\p{N}])_+|_+(?![\p{L}\p{N}])/gu, " ")
    .split(/\s+/u)
    .filter(Boolean).length;
