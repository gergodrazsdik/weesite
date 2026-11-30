// What the Markdown editor's toolbar and Enter in a list do to the text (T-0223, T-0239), without
// the textarea: each edit says which part of the text to replace, with what, and what to select
// afterwards, so <ws-md-editor> applies it and `node --test` checks it (tests/scripts/). Also the
// word count.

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

// A line's list or quote marker: the indent, quote marks, then a list marker ("-", "*", "+", "1."
// or "1)") with its spacing and a task box.
const MARKER = /^([ \t]*)((?:>[ \t]?)*)(?:([ \t]*)(?:([-*+])|(\d{1,9})([.)]))([ \t]+)(\[[ xX]\](?:[ \t]+|$))?)?/u;
// "- - -" and "* * *" are rules, not items.
const RULE_LINE = /^ {0,3}([-*_])(?:[ \t]*\1){2,}[ \t]*$/u;
const FENCE = /^ {0,3}(`{3,}|~{3,})/u;

/**
 * Whether the line starting at lineStart is inside a fenced code block (``` or ~~~): the fences
 * above it are counted, a closing fence being at least as long as its opening one.
 * @param {string} value
 * @param {number} lineStart
 */
function inCodeFence(value, lineStart) {
  let open = null;
  for (const raw of value.slice(0, lineStart).split("\n").slice(0, -1)) {
    const line = raw.endsWith("\r") ? raw.slice(0, -1) : raw;
    const fence = FENCE.exec(line)?.[1];
    if (!fence) {
      continue;
    }
    if (open === null) {
      open = fence;
    } else if (fence[0] === open[0] && fence.length >= open.length && line.trim() === fence) {
      open = null;
    }
  }
  return open !== null;
}

/**
 * What Enter does in a list or quote (T-0239): after an item, a new line with the same marker and
 * indent ("3." followed by "4.", a task as "- [ ] "), the rest of the line after the caret moving
 * to it; on an empty item, the marker comes off and the list ends with a blank line. Null when
 * Enter is left to the browser: no marker, the caret before the marker's end, a selection over
 * lines, a rule, or a line in a code block.
 * @param {string} value
 * @param {number} start
 * @param {number} end
 * @returns {Edit | null}
 */
export function continueList(value, start, end) {
  if (value.slice(start, end).includes("\n")) {
    return null;
  }
  const lineStart = value.lastIndexOf("\n", start - 1) + 1;
  const newline = value.indexOf("\n", end);
  const lineEnd = newline < 0 ? value.length : newline;
  // Windows line endings: the "\r" isn't the line's, and new lines get one too (on the last line,
  // as the line before it ends).
  const crlf = value[lineEnd - 1] === "\r";
  const textEnd = crlf ? lineEnd - 1 : lineEnd;
  const eol = crlf || (newline < 0 && value[lineStart - 2] === "\r") ? "\r\n" : "\n";
  const line = value.slice(lineStart, textEnd);
  const match = MARKER.exec(line);
  const [marker, indent, quote, inner, bullet, number, delimiter, spacing, task] = match;
  if ((!quote && !bullet && !number) || RULE_LINE.test(line) || start - lineStart < marker.length || inCodeFence(value, lineStart)) {
    return null;
  }
  const caretEnd = Math.min(end, textEnd);
  if (line.slice(marker.length).trim() === "") {
    // An empty item ends the list: a blank line, then the caret on the next. In a quote, an empty
    // list item ends the list but not the quote.
    const kept = (bullet || number) && quote ? indent + quote + (inner ?? "") : "";
    const text = kept.trimEnd() + eol + kept;
    return { text, start: lineStart, end: Math.max(caretEnd, textEnd), from: lineStart + text.length, to: lineStart + text.length };
  }
  let next = indent + quote;
  if (bullet) {
    next += inner + bullet + spacing + (task ? "[ ] " : "");
  } else if (number) {
    next += inner + String(Number(number) + 1) + delimiter + spacing + (task ? "[ ] " : "");
  }
  const text = eol + next;
  return { text, start, end: Math.max(start, caretEnd), from: start + text.length, to: start + text.length };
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
