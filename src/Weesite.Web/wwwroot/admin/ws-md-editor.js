// <ws-md-editor>: enhances the edit page's Markdown textarea (ADR 0005, ADR 0006). Without
// JavaScript the textarea and Save work on their own; this adds a bar with a formatting toolbar,
// the media picker and Write / Split / Preview, a live preview rendered by the server, the word
// count and reading time kept current, files dropped or pasted on the text going to the media
// picker, autosave of unsaved text in this browser, and keyboard shortcuts.
//
// Markup: <ws-md-editor preview-url="/admin/preview" storage-key="..." [saved] [created-key="..."]>
// wrapping the label and textarea of a form that has an antiforgery token and a submit button
// value="save".
// A <ws-media-picker> in the same form moves into the bar.
// Its texts are the element's data attributes, written by the page from its resources (T-0222).
//
// Written with Lit, in the light DOM (T-0228): the bar, the panes, the foot and the dialogs render
// from the editor's state, with the page's label, textarea and picker moved into them. The
// toolbar (md-toolbar.js), the Code block dialog (md-code-dialog.js) and the autosave
// (md-autosave.js) are modules of their own.

import { LitElement, html, nothing } from "lit";
import { DialogController } from "./dialog-controller.js";
import { MdAutosave } from "./md-autosave.js";
import { MdCodeDialog } from "./md-code-dialog.js";
import { continueList, countWords, markdownEdit } from "./md-edits.js";
import { MdToolbar } from "./md-toolbar.js";
import { syncScroll } from "./scroll-sync.js";
import { readJson, writeJson } from "../stored.js";
import { fill } from "../texts.js";

const LAYOUTS = ["write", "split", "preview"];
const LAYOUT_KEY = "weesite:editor-layout";
const WORDS_PER_MINUTE = 220;

const debounce = (fn, ms) => {
  let timer;
  return (...args) => {
    clearTimeout(timer);
    timer = setTimeout(() => fn(...args), ms);
  };
};

class WsMdEditor extends LitElement {
  static properties = {
    // Write, split or preview, as data-layout: the styles lay the panes out by it.
    layout: { attribute: "data-layout", reflect: true },
    // Files are dragged over the text.
    dropping: { state: true },
  };

  constructor() {
    super();
    this.dropping = false;
  }

  // Light DOM, after what the page put in it: its label and textarea move into the panes.
  createRenderRoot() {
    return this;
  }

  connectedCallback() {
    super.connectedCallback();
    this.textarea = this.querySelector("textarea");
    this.form = this.textarea?.form;
    if (!this.textarea || !this.form || this.ready) {
      return;
    }
    this.ready = true;

    const { id } = this.textarea;
    this.label = this.querySelector("label");
    this.label?.classList.add("lbl");
    this.textarea.classList.add("md-src");
    // Its own picker: the page can have another, for the social card's image.
    this.picker = this.form.querySelector(`ws-media-picker[for="${id}"]`);
    this.previewUrl = this.getAttribute("preview-url");
    if (this.previewUrl) {
      this.classList.add("with-preview");
    }
    // The words and reading time are in the page's top bar, beside the saved time (F-0128):
    // "<span id="{textarea}-stats" data-template="{words} words · {minutes} min read">".
    // The page renders it as the site counts, in the plain text; as the text changes, each preview
    // brings the new count (F-0181), so table pipes and list markers don't count as words.
    this.stats = document.getElementById(`${id}-stats`);

    this.toolbar = new MdToolbar(this, (action, button) => this.run(action, button));
    this.code = new MdCodeDialog(this, this.textarea, (language) => this.insertCodeBlock(language));
    this.table = new DialogController(this, () => this.querySelector(`:scope > dialog[aria-labelledby="${id}-table-title"]`));
    this.setLayout(readJson(LAYOUT_KEY) ?? "split");
    new MdAutosave(this, this.textarea).start();
    this.textarea.addEventListener("keydown", (event) => this.onKey(event));
    this.textarea.addEventListener("paste", (event) => this.pasted(event));
  }

  render() {
    if (!this.ready) {
      return nothing;
    }
    const words = this.dataset;
    return html`<div class="md-bar">${this.label ?? nothing}${this.toolbar.render(this.textarea.id)}${this.picker ?? nothing}<div class="seg-ctl layouts" role="group" aria-label=${words.layoutLabel ?? ""}>${LAYOUTS.map(
      // data-layout-write, data-layout-split, data-layout-preview.
      (layout) => html`<button type="button" data-layout=${layout} aria-pressed=${String(layout === this.layout)} @click=${() => this.setLayout(layout)}>${words[`layout${layout[0].toUpperCase()}${layout.slice(1)}`] ?? ""}</button>`,
    )}</div></div>
      <div class=${this.dropping ? "md-panes dropping" : "md-panes"} @dragover=${this.dragOver} @dragleave=${() => (this.dropping = false)} @drop=${this.dropped}>${this.textarea}${this.previewUrl
        ? // It scrolls on its own beside the text, so the keyboard can reach it (WCAG 2.1.1).
          html`<section class="live-preview md-prev content" aria-label=${words.livePreview ?? ""} tabindex="0" ?hidden=${this.layout === "write"}></section>`
        : nothing}</div>
      <div class="md-foot"><span>${words.kind ?? ""}</span><span>${words.dropHint ?? ""}</span></div>
      ${this.code.render()}${this.tableDialog()}`;
  }

  firstUpdated() {
    this.preview = this.querySelector(":scope > .md-panes > .md-prev");
    this.startPreview();
  }

  updated(changed) {
    if (changed.has("layout")) {
      this.scrollSync?.refresh();
    }
  }

  showWords(words) {
    const template = this.stats?.dataset.template;
    if (!template || !Number.isInteger(words) || words < 0) {
      return;
    }
    // No reading time for an empty text (U-45).
    if (words === 0 && this.stats.dataset.templateEmpty) {
      this.stats.textContent = this.stats.dataset.templateEmpty;
      return;
    }
    this.stats.textContent = template
      .replace("{words}", String(words))
      .replace("{minutes}", String(Math.max(1, Math.ceil(words / WORDS_PER_MINUTE))));
  }

  // The textarea is the page's, so its hiding is set here; the rest renders from the layout.
  setLayout(layout) {
    const chosen = LAYOUTS.includes(layout) ? layout : "split";
    this.layout = chosen;
    this.textarea.hidden = chosen === "preview";
    writeJson(LAYOUT_KEY, chosen);
  }

  // A toolbar button: a dialog, or an edit at once.
  run(action, button) {
    if (action.dialog === "code") {
      this.code.open(button);
    } else if (action.dialog === "table") {
      this.openTable(button);
    } else {
      this.apply(action);
    }
  }

  // Wraps the selection (or a placeholder) in the action's markers, or prefixes its lines, or takes
  // the markers off (md-edits.js).
  apply(action) {
    const { textarea } = this;
    if (textarea.hidden) {
      this.setLayout("split");
    }
    this.edit(markdownEdit(action, textarea.value, textarea.selectionStart, textarea.selectionEnd));
  }

  // Puts an edit (md-edits.js) in the text as typing would, so Ctrl+Z takes it back as one step:
  // setRangeText changes the value outside the browser's undo history. execCommand is deprecated
  // but still the only way into it for a textarea; where it does nothing, setRangeText.
  edit({ text, start, end, from, to }) {
    const { textarea } = this;
    textarea.focus();
    textarea.setSelectionRange(start, end);
    const typed = text === "" ? start === end || document.execCommand("delete") : document.execCommand("insertText", false, text);
    if (!typed) {
      textarea.setRangeText(text, start, end, "end");
      textarea.dispatchEvent(new Event("input", { bubbles: true }));
    }
    textarea.setSelectionRange(from, to);
  }

  // The Table dialog (F-0100): how many columns and rows, then a table of that size with the
  // first heading selected, ready to type over.
  async openTable(opener) {
    await this.table.open(opener);
    this.table.dialog?.querySelector(`#${this.textarea.id}-table-columns`)?.select();
  }

  tableDialog() {
    if (!this.table.used) {
      return nothing;
    }
    const id = `${this.textarea.id}-table`;
    const words = this.dataset;
    return html`<dialog class="code-dialog table-dialog" aria-labelledby="${id}-title"><form method="dialog" @submit=${this.tableSubmitted}>
      <h2 id="${id}-title">${words.tableTitle ?? ""}</h2>
      <div class="table-size">
        <div><label for="${id}-columns">${words.tableColumns ?? ""}</label><input id="${id}-columns" type="number" min="1" max="10" value="3" required></div>
        <div><label for="${id}-rows">${words.tableRows ?? ""}</label><input id="${id}-rows" type="number" min="1" max="50" value="3" required aria-describedby="${id}-help"></div>
      </div>
      <p id="${id}-help" class="help">${words.tableRowsHelp ?? ""}</p>
      <div class="dialog-actions">
        <button type="button" class="btn cancel" @click=${() => this.table.close()}>${words.cancel ?? ""}</button>
        <button type="submit" class="btn primary">${words.insert ?? ""}</button>
      </div>
    </form></dialog>`;
  }

  tableSubmitted(event) {
    event.preventDefault();
    const form = event.currentTarget;
    if (!form.reportValidity()) {
      return;
    }
    this.table.close(this.textarea);
    const value = (name) => Number(form.querySelector(`#${this.textarea.id}-table-${name}`).value);
    this.insertTable(value("columns"), value("rows"));
  }

  insertTable(columns, rows) {
    const line = (cells) => `| ${cells.join(" | ")} |`;
    const headings = Array.from({ length: columns }, (_, i) => fill(this.dataset.tableColumn, String(i + 1)));
    const table = [
      line(headings),
      line(headings.map(() => "---")),
      ...Array.from({ length: rows }, () => line(headings.map(() => " "))),
    ].join("\n");
    this.apply({ block: table, select: headings[0] });
  }

  // A fence for the language chosen in the Code block dialog, around the selection.
  insertCodeBlock(language) {
    const fence = language.fences[0];
    const empty = this.textarea.selectionStart === this.textarea.selectionEnd;
    const placeholder = this.dataset.placeholderCode ?? "";
    this.apply({ block: (selected) => `\`\`\`${fence}\n${selected || placeholder}\n\`\`\`` });
    if (empty) {
      // The caret is at the block's end: select the placeholder, ready to type over. (Searching for
      // "code" could hit the fence name, as in typst-code.)
      const end = this.textarea.selectionEnd - "\n```".length;
      this.textarea.setSelectionRange(end - placeholder.length, end);
    }
  }

  onKey(event) {
    if (event.key === "Enter") {
      this.enter(event);
      return;
    }
    if (!(event.ctrlKey || event.metaKey) || event.altKey) {
      return;
    }
    const key = event.key.toLowerCase();
    if (key === "s") {
      event.preventDefault();
      this.form.querySelector('button[type="submit"][value="save"]')?.click();
      return;
    }
    const action = this.toolbar.shortcut(key);
    if (action) {
      event.preventDefault();
      this.apply(action);
    }
  }

  // Plain Enter in a list or quote starts the next item, or ends the list on an empty one
  // (T-0239). Shift+Enter, Enter with a modifier and Enter that ends an IME composition stay the
  // browser's.
  enter(event) {
    if (event.shiftKey || event.ctrlKey || event.metaKey || event.altKey || event.isComposing || event.keyCode === 229) {
      return;
    }
    const { textarea } = this;
    const edit = continueList(textarea.value, textarea.selectionStart, textarea.selectionEnd);
    if (edit) {
      event.preventDefault();
      this.edit(edit);
    }
  }

  // The live preview, rendered by the server as the text changes; without one, the words are
  // counted here (F-0224).
  startPreview() {
    const countHere = () => this.showWords(countWords(this.textarea.value));
    if (!this.preview) {
      this.textarea.addEventListener("input", debounce(countHere, 400));
      return;
    }
    // Side by side, the panes follow each other's scrolling (F-0180).
    this.scrollSync = syncScroll(
      this.textarea,
      this.preview,
      () => this.layout === "split" && this.textarea.offsetTop === this.preview.offsetTop,
    );

    // Only the latest render is shown: an earlier, slower one arriving later is dropped (F-0119).
    let latest = 0;
    const render = debounce(async () => {
      const body = new FormData();
      body.set("markdown", this.textarea.value);
      body.set("__RequestVerificationToken", this.form.querySelector('input[name="__RequestVerificationToken"]')?.value ?? "");
      const request = ++latest;
      try {
        const response = await fetch(this.previewUrl, { method: "POST", body, credentials: "same-origin" });
        if (request !== latest) {
          return;
        }
        if (response.redirected) {
          // Sent to the sign-in page: the session ended (F-0114).
          this.preview.textContent = this.dataset.signedOut ?? "";
        } else if (response.ok) {
          // Server-rendered and sanitized by the same renderer as the public site.
          this.preview.innerHTML = await response.text();
          this.scrollSync.refresh();
          const words = response.headers.get("Weesite-Words");
          if (words !== null) {
            this.showWords(Number(words));
          } else {
            countHere();
          }
          return;
        }
        countHere();
        if (response.status === 413) {
          // Over the length limit: the server says so, as plain text.
          this.preview.textContent = await response.text();
        } else if (response.status === 429) {
          this.preview.textContent = this.dataset.tooOften ?? "";
        }
      } catch {
        // Offline: the preview just stops updating; the count goes on.
        if (request === latest) {
          countHere();
        }
      }
    }, 400);
    this.textarea.addEventListener("input", render);
    render();
  }

  // Files dropped or pasted on the text (a screenshot, an image copied from elsewhere) open the
  // media picker with the file chosen, to add its description; pasted text is left alone. The
  // picker is looked up when it happens: its script loads after this one, so at setup it isn't
  // ready yet (which once left drops doing nothing).
  get readyPicker() {
    const element = this.form.querySelector(`ws-media-picker[for="${this.textarea.id}"]`);
    return element?.openWithFile ? element : null;
  }

  dragOver(event) {
    if (event.dataTransfer?.types.includes("Files") && this.readyPicker) {
      event.preventDefault();
      this.dropping = true;
    }
  }

  dropped(event) {
    const file = event.dataTransfer?.files?.[0];
    this.dropping = false;
    const target = this.readyPicker;
    if (file && target) {
      event.preventDefault();
      target.openWithFile(file);
    }
  }

  pasted(event) {
    const file = [...(event.clipboardData?.files ?? [])][0];
    const target = this.readyPicker;
    if (file && target) {
      event.preventDefault();
      target.openWithFile(file);
    }
  }
}

customElements.define("ws-md-editor", WsMdEditor);
