// A comment's text without the page (T-0223): the texts the comments fill in, quotes cut to fit,
// relative dates, the addresses that become links and the paragraphs and quotes a text reads as.
// Pure functions, no DOM, so `node --test` checks them (tests/scripts/); comments.js and
// comment-parts.js build the page from them.

// A text from the element's data attributes with {0}, {1}… filled in.
export const fill = (template, ...values) => values.reduce((text, value, index) => text.replace(`{${index}}`, value ?? ""), template ?? "");

// The most a quote may take of the comment box: a third of its limit, so a reply fits (F-0250).
export const quoteMax = (box) => Math.floor((box.maxLength > 0 ? box.maxLength : 1000) / 3);

// A comment's text cut to at most max characters, between words, with "…" where it was cut: an
// address that would be cut in two goes whole.
export const excerpt = (text, max) => {
  if (text.length <= max) {
    return text;
  }
  const cut = text.slice(0, max);
  const space = cut.search(/\s\S*$/);
  return `${(space > 0 ? cut.slice(0, space) : cut).trimEnd()} …`;
};

// "5 minutes ago", "2 days ago"; null from a year on, when the date itself reads better. now is
// for the tests.
export const relative = (date, lang, now = Date.now()) => {
  const seconds = (date.getTime() - now) / 1000;
  const away = Math.abs(seconds);
  const steps = [
    [60, 1, "second"],
    [3600, 60, "minute"],
    [86400, 3600, "hour"],
    [604800, 86400, "day"],
    [2629800, 604800, "week"],
    [31557600, 2629800, "month"],
  ];
  const step = steps.find(([below]) => away < below);
  if (!step) {
    return null;
  }
  try {
    const format = new Intl.RelativeTimeFormat(lang || undefined, { numeric: "auto" });
    return format.format(Math.round(seconds / step[1]), step[2]);
  } catch {
    return null;
  }
};

// Quotes nest this deep; a deeper > or | stays in the text (as CommentSection.razor's QuoteDepth).
const QUOTE_DEPTH = 4;

// The addresses in a published comment's text as links, as the server finds them (VisitorText.Links):
// http(s):// or www., without the punctuation after them, a closing bracket only with its opening
// one.
const LINK = /(?:\bhttps?:\/\/|\bwww\.)[^\s<>"]+/gi;

// The addresses in a text: where each starts, its text and the address it goes to.
export const findLinks = (text) => {
  const found = [];
  for (const match of text.matchAll(LINK)) {
    let value = match[0].replace(/[.,;:!?'"*_]+$/, "");
    const count = (c) => [...value].filter((x) => x === c).length;
    while (value.length > 0 && (value.endsWith(")") || value.endsWith("]")) && count(value.endsWith(")") ? "(" : "[") < count(value.at(-1))) {
      value = value.slice(0, -1).replace(/[.,;:!?]+$/, "");
    }
    if (value.length <= 4) {
      continue;
    }
    let url;
    try {
      url = new URL(/^www\./i.test(value) ? `https://${value}` : value);
    } catch {
      continue;
    }
    if (url.protocol !== "http:" && url.protocol !== "https:") {
      continue;
    }
    found.push({ index: match.index, value, href: url.href });
  }
  return found;
};

// A text's lines as runs of quoted lines (without their mark) and paragraphs between empty lines:
// { paragraph: "text" } or { quote: [blocks] }. A quote's own lines are read the same way, so a
// quote of a quote nests, as the server renders the published ones (CommentSection.razor).
export const textBlocks = (lines, depth = 1) => {
  const found = [];
  let run = null;
  let quoting = false;
  const flush = () => {
    if (run && run.some((line) => line.length > 0)) {
      found.push(quoting ? { quote: textBlocks(run, depth + 1) } : { paragraph: run.join("\n") });
    }
    run = null;
  };
  for (const line of lines) {
    const quote = depth <= QUOTE_DEPTH && (line.startsWith(">") || line.startsWith("|"));
    if (run && (quote !== quoting || (!quote && line.length === 0))) {
      flush();
    }
    if (!quote && line.length === 0) {
      continue;
    }
    run ??= [];
    quoting = quote;
    run.push(quote ? line.slice(1).replace(/^ +/, "") : line);
  }
  flush();
  return found;
};
