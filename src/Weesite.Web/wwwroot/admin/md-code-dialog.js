// The Markdown editor's Code block dialog (ws-md-editor.js, T-0068, T-0228): search the languages
// that highlight, then insert a fence for one around the selection. A combobox: the field keeps
// focus, arrows move through the list, Enter or a click inserts, Escape closes. A reactive
// controller: the editor renders it and does the insert.

import { html, nothing } from "lit";
import { live } from "lit/directives/live.js";
import { DialogController } from "./dialog-controller.js";
import { fill } from "../texts.js";

// Name or fence name containing the query; exact fence names first, then names that start with it.
const find = (languages, query) => {
  const q = query.trim().toLowerCase();
  const rank = (language) =>
    language.fences.includes(q) ? 0 : language.name.toLowerCase().startsWith(q) ? 1 : language.fences.some((f) => f.startsWith(q)) ? 2 : 3;
  return languages
    .filter((l) => q === "" || l.name.toLowerCase().includes(q) || l.fences.some((f) => f.includes(q)))
    .map((language, order) => ({ language, order }))
    .sort((a, b) => (q === "" ? a.order - b.order : rank(a.language) - rank(b.language) || a.order - b.order))
    .map((m) => m.language);
};

export class MdCodeDialog {
  /**
   * @param {HTMLElement} host The editor: its data attributes have the texts, its code-languages attribute the languages.
   * @param {HTMLTextAreaElement} text The text the fence goes in: the dialog's ids start with its id.
   * @param {(language: { name: string, fences: string[] }) => void} insert Puts a fence for the language in the text.
   */
  constructor(host, text, insert) {
    this.host = host;
    this.text = text;
    this.id = `${text.id}-code`;
    this.insert = insert;
    this.query = "";
    this.matches = [];
    this.active = 0;
    this.modal = new DialogController(host, () => host.querySelector(`:scope > dialog[aria-labelledby="${this.id}-title"]`));
    host.addController(this);
  }

  // Read when the dialog is first opened.
  get languages() {
    if (!this.all) {
      let languages = [];
      try {
        languages = JSON.parse(this.host.getAttribute("code-languages") ?? "[]");
      } catch {
        languages = [];
      }
      this.all = [{ name: this.host.dataset.codePlainText ?? "", fences: ["text"] }, ...languages];
    }
    return this.all;
  }

  async open(opener) {
    this.filter("");
    await this.modal.open(opener);
    this.modal.dialog?.querySelector(`#${this.id}-search`)?.focus();
  }

  filter(query) {
    this.query = query;
    this.matches = find(this.languages, query);
    this.active = 0;
    this.scroll = true;
    this.host.requestUpdate();
  }

  move(step) {
    if (this.matches.length === 0) {
      return;
    }
    this.active = (this.active + step + this.matches.length) % this.matches.length;
    this.scroll = true;
    this.host.requestUpdate();
  }

  choose(language) {
    this.modal.close(this.text);
    this.insert(language);
  }

  // The active option kept in view, after it's drawn.
  hostUpdated() {
    if (this.scroll) {
      this.scroll = false;
      this.modal.dialog?.querySelector(`#${this.id}-list-${this.active}`)?.scrollIntoView({ block: "nearest" });
    }
  }

  onKey = (event) => {
    if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      this.move(event.key === "ArrowDown" ? 1 : -1);
    } else if (event.key === "Enter") {
      event.preventDefault();
      if (this.matches.length > 0) {
        this.choose(this.matches[this.active]);
      }
    } else if (event.key === "Escape") {
      // A search field's first Escape only clears it: close at once (F-0091 L4).
      event.preventDefault();
      this.modal.close();
    }
  };

  onClick = (event) => {
    const option = event.target.closest("[role=option]");
    if (option) {
      this.choose(this.matches[Number(option.dataset.index)]);
    }
  };

  render() {
    if (!this.modal.used) {
      return nothing;
    }
    const { id, matches, active } = this;
    const words = this.host.dataset;
    const none = matches.length === 0;
    return html`<dialog class="code-dialog" aria-labelledby="${id}-title">
      <h2 id="${id}-title">${words.codeTitle ?? ""}</h2>
      <label for="${id}-search">${words.codeLanguage ?? ""}</label>
      <input id="${id}-search" type="search" autocomplete="off" spellcheck="false" role="combobox" aria-autocomplete="list" aria-expanded="true" aria-controls="${id}-list" aria-describedby="${id}-help" aria-activedescendant=${none ? nothing : `${id}-list-${active}`} .value=${live(this.query)} @input=${(event) => this.filter(event.target.value)} @keydown=${this.onKey}>
      <ul id="${id}-list" class="code-languages" role="listbox" aria-label=${words.codeLanguages ?? ""} @click=${this.onClick}>${matches.map(
        (language, index) => html`<li id="${id}-list-${index}" role="option" data-index=${index} aria-selected=${String(index === active)}><span class="name">${language.name}</span><span class="fences">${language.fences.join(", ")}</span></li>`,
      )}${none ? html`<li class="none">${words.codeNone ?? ""}</li>` : nothing}</ul>
      <p id="${id}-help" class="help">${words.codeHelp ?? ""}</p>
      <p class="visually-hidden" role="status">${none ? (words.codeNoneStatus ?? "") : fill(words.codeCount, String(matches.length))}</p>
      <div class="dialog-actions"><button type="button" class="btn" @click=${() => this.modal.close()}>${words.cancel ?? ""}</button></div>
    </dialog>`;
  }
}
