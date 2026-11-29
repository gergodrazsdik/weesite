// The pieces <ws-comments> builds comments from (T-0214): elements and buttons, and a comment's
// text as the page shows it. Shared by comments.js and comments-moderation.js, which loads only for
// a post's moderators. What a text says, without the DOM, is comment-text.js's.

import { findLinks, textBlocks } from "./comment-text.js";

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

// A published comment's addresses as links (findLinks), marked rel="ugc nofollow noopener", as
// CommentSection.razor marks them.
const linked = (paragraph, text) => {
  let at = 0;
  for (const { index, value, href } of findLinks(text)) {
    paragraph.append(text.slice(at, index));
    const link = element("a", null, value);
    link.href = href;
    link.rel = "ugc nofollow noopener";
    paragraph.append(link);
    at = index + value.length;
  }
  paragraph.append(text.slice(at));
  return paragraph;
};

// The text's blocks (textBlocks) into box. A published comment's addresses are links; a waiting
// one's stay text, as the moderators' list shows them.
const render = (box, blocks, links) => {
  for (const block of blocks) {
    if ("quote" in block) {
      const quote = element("blockquote");
      render(quote, block.quote, links);
      box.append(quote);
    } else {
      box.append(links ? linked(element("p"), block.paragraph) : element("p", null, block.paragraph));
    }
  }
};

// A comment's text as the page shows it: paragraphs, and lines starting with > or | as quotes, as
// the server renders the published ones (CommentSection.razor).
export const quoted = (text, links = false) => {
  const box = element("div", "comment-text");
  render(box, textBlocks((text ?? "").split("\n")), links);
  return box;
};
