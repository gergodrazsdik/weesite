// The pieces <ws-comments> builds comments from (T-0214): elements and buttons, and a comment's
// text as the page shows it. Shared by comments.js and comments-moderation.js, which loads only for
// a post's moderators.

export const element = (tag, className, text) => {
  const node = document.createElement(tag);
  if (className) {
    node.className = className;
  }
  if (text !== undefined) {
    node.textContent = text;
  }
  return node;
};

export const button = (text, className = "btn small") => {
  const node = element("button", className, text);
  node.type = "button";
  return node;
};

// Icons for the comments' buttons (T-0165): each button keeps its name for screen readers and a tooltip.
const ICONS = {
  reply: ["M9 14 4 9l5-5", "M4 9h10.5a5.5 5.5 0 0 1 0 11H11"],
  edit: ["M12 20h9", "M16.5 3.5a2.1 2.1 0 0 1 3 3L7 19l-4 1 1-4Z"],
  delete: ["M3 6h18", "M8 6V4h8v2", "M19 6l-1 14H6L5 6"],
  approve: ["M20 6 9 17l-5-5"],
  reject: ["M18 6 6 18", "M6 6l12 12"],
};

export const iconButton = (label, icon, className = "btn small icon") => {
  const node = button("", className);
  node.setAttribute("aria-label", label ?? "");
  node.title = label ?? "";
  const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
  for (const [name, value] of Object.entries({ width: "16", height: "16", viewBox: "0 0 24 24", fill: "none", stroke: "currentColor", "stroke-width": "2", "stroke-linecap": "round", "stroke-linejoin": "round", "aria-hidden": "true", focusable: "false" })) {
    svg.setAttribute(name, value);
  }
  for (const d of ICONS[icon] ?? []) {
    const path = document.createElementNS("http://www.w3.org/2000/svg", "path");
    path.setAttribute("d", d);
    svg.append(path);
  }
  node.append(svg);
  return node;
};

// Quotes nest this deep; a deeper > or | stays in the text (as CommentSection.razor's QuoteDepth).
const QUOTE_DEPTH = 4;

// The addresses in a published comment's text as links, as the server finds them (VisitorText.Links):
// http(s):// or www., without the punctuation after them, a closing bracket only with its opening
// one; marked rel="ugc nofollow noopener", as CommentSection.razor marks them.
const LINK = /(?:\bhttps?:\/\/|\bwww\.)[^\s<>"]+/gi;

const linked = (paragraph, text) => {
  let at = 0;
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
    paragraph.append(text.slice(at, match.index));
    const link = element("a", null, value);
    link.href = url.href;
    link.rel = "ugc nofollow noopener";
    paragraph.append(link);
    at = match.index + value.length;
  }
  paragraph.append(text.slice(at));
  return paragraph;
};

// Runs of quoted lines (without their mark) and paragraphs between empty lines, into box; a quote's
// own lines are read the same way, so a quote of a quote nests. A published comment's addresses are
// links; a waiting one's stay text, as the moderators' list shows them.
const blocks = (box, text, depth, links) => {
  let lines = null;
  let quoting = false;
  const flush = () => {
    if (lines && lines.some((line) => line.length > 0)) {
      if (quoting) {
        const quote = element("blockquote");
        blocks(quote, lines, depth + 1, links);
        box.append(quote);
      } else {
        box.append(links ? linked(element("p"), lines.join("\n")) : element("p", null, lines.join("\n")));
      }
    }
    lines = null;
  };
  for (const line of text) {
    const quote = depth <= QUOTE_DEPTH && (line.startsWith(">") || line.startsWith("|"));
    if (lines && (quote !== quoting || (!quote && line.length === 0))) {
      flush();
    }
    if (!quote && line.length === 0) {
      continue;
    }
    lines ??= [];
    quoting = quote;
    lines.push(quote ? line.slice(1).replace(/^ +/, "") : line);
  }
  flush();
};

// A comment's text as the page shows it: paragraphs, and lines starting with > or | as quotes, as
// the server renders the published ones (CommentSection.razor).
export const quoted = (text, links = false) => {
  const box = element("div", "comment-text");
  blocks(box, (text ?? "").split("\n"), 1, links);
  return box;
};
