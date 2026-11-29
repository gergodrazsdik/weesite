// The Markdown editor's formatting toolbar (ws-md-editor.js, T-0228): its buttons, their names
// and shortcuts, and the toolbar pattern, one tab stop with the arrow keys moving along it
// (F-0091 L27). A reactive controller: the editor renders it in its bar and says what a button does.

import { html, svg } from "lit";
import { fill } from "../texts.js";

// name and placeholder are the editor's data attributes with the texts (data-tool-bold,
// data-placeholder-bold): the toolbar reads them into its own list (actions).
const ACTIONS = [
  { name: "toolBold", glyph: "B", className: "bold", key: "b", before: "**", after: "**", placeholder: "placeholderBold" },
  { name: "toolItalic", glyph: "I", className: "italic", key: "i", before: "_", after: "_", placeholder: "placeholderItalic" },
  { name: "toolHeading", glyph: "H2", className: "mono", line: "## ", placeholder: "placeholderHeading" },
  { name: "toolLink", icon: svg`<path d="M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1"></path><path d="M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1"></path>`, key: "k", before: "[", after: "](https://)", placeholder: "placeholderLink", selectAfter: "https://" },
  { name: "toolCode", glyph: "{ }", className: "mono", before: "`", after: "`", placeholder: "placeholderCode" },
  { name: "toolCodeBlock", icon: svg`<path d="M8 8l-4 4 4 4M16 8l4 4-4 4"></path><path d="M13.5 6l-3 12"></path>`, dialog: "code" },
  { name: "toolList", icon: svg`<path d="M9 6h11M9 12h11M9 18h11"></path><circle cx="4.5" cy="6" r="1"></circle><circle cx="4.5" cy="12" r="1"></circle><circle cx="4.5" cy="18" r="1"></circle>`, line: "- ", placeholder: "placeholderItem" },
  { name: "toolNumbered", icon: svg`<path d="M10 6h10M10 12h10M10 18h10"></path><path d="M4 4h1.5v4M4 8h3"></path><path d="M4 14.5a1.5 1.5 0 0 1 3 0c0 1.5-3 2-3 3.5h3"></path>`, numbered: true, placeholder: "placeholderItem" },
  { name: "toolTasks", icon: svg`<rect x="3" y="4" width="5" height="5" rx="1"></rect><path d="M4.2 6.6l1.1 1.1 1.8-2"></path><rect x="3" y="14" width="5" height="5" rx="1"></rect><path d="M11 6.5h10M11 16.5h10"></path>`, line: "- [ ] ", placeholder: "placeholderTask" },
  { name: "toolRule", icon: svg`<path d="M3 12h18"></path><path d="M8 7h8M8 17h8" opacity=".45"></path>`, block: "---" },
  { name: "toolTable", icon: svg`<rect x="3" y="5" width="18" height="14" rx="1.5"></rect><path d="M3 10h18M3 14.5h18M10 5v14"></path>`, dialog: "table" },
];

export class MdToolbar {
  /**
   * @param {HTMLElement} host The editor, whose data attributes have the texts.
   * @param {(action: object, button: HTMLButtonElement) => void} run What a button does.
   */
  constructor(host, run) {
    this.host = host;
    this.run = run;
    this.actions = ACTIONS.map((action) => ({
      ...action,
      name: host.dataset[action.name] ?? "",
      placeholder: action.placeholder && (host.dataset[action.placeholder] ?? ""),
    }));
    // The button Tab comes back to: the one left last.
    this.current = 0;
    host.addController(this);
  }

  // The action a Ctrl or Cmd shortcut runs, if any.
  shortcut(key) {
    return this.actions.find((action) => action.key === key);
  }

  /** @param {string} controls The id of the text the buttons change. */
  render(controls) {
    const { dataset } = this.host;
    return html`<div class="tools" role="toolbar" aria-label=${dataset.formatting ?? ""} aria-controls=${controls} @keydown=${this.onKey}>${this.actions.map((action, index) => this.button(action, index))}</div>`;
  }

  // The glyph is for the eye; the name, for assistive technology, is visually hidden text. The
  // tooltip names the shortcut, and screen readers read it as the description, so no
  // aria-keyshortcuts: NVDA said the shortcut twice, "Bold (Ctrl+B), Control+B" (T-0123).
  button(action, index) {
    const glyph = action.icon
      ? html`<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" focusable="false">${action.icon}</svg>`
      : action.glyph;
    const title = action.key ? fill(this.host.dataset.shortcut, action.name, action.key.toUpperCase()) : action.name;
    return html`<button type="button" class=${`tool ${action.className ?? ""}`.trim()} tabindex=${index === this.current ? 0 : -1} title=${title} @click=${(event) => this.run(action, event.currentTarget)}><span aria-hidden="true">${glyph}</span><span class="visually-hidden">${action.name}</span></button>`;
  }

  // The toolbar pattern: Left and Right move to the next button, Home and End to the ends.
  onKey = (event) => {
    const buttons = [...event.currentTarget.querySelectorAll("button")];
    const current = buttons.indexOf(document.activeElement);
    if (current < 0) {
      return;
    }
    const next = { ArrowRight: current + 1, ArrowLeft: current - 1, Home: 0, End: buttons.length - 1 }[event.key];
    if (next === undefined) {
      return;
    }
    event.preventDefault();
    this.current = (next + buttons.length) % buttons.length;
    this.host.requestUpdate();
    buttons[this.current].focus();
  };
}
