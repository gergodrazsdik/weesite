// <ws-media-picker>: inserts stored or newly uploaded media into the editor's Markdown textarea.
// Without JavaScript the element shows only its content: a link to the media page, where files are
// uploaded and their Markdown copied. With it, a button opens a dialog to upload a file or choose a
// stored one, and the Markdown goes in at the cursor.
//
// Markup: <ws-media-picker for="<textarea id>" list-url="/admin/media.json" upload-url="/admin/media"
// accept=".jpg,..."> inside a form that has an antiforgery token. The dialog is placed outside that
// form (forms can't nest).
//
// With mode="field" (F-0098), for= names a text field instead and alt-for= its description field:
// the dialog offers images only, and choosing one fills both fields (the social card's image). Its
// ids start with the field's, so a page can have both kinds.
//
// Written with Lit (T-0226, a trial): the button and the dialog render from the picker's state,
// in the light DOM, so the admin's styles apply. The dialog renders into document.body with
// lit-html's render(), outside the editor's form.
import { LitElement, html, nothing, render } from "lit";
import { live } from "lit/directives/live.js";
import { acceptDrops, preview } from "./files.js";

// How many stored files the dialog shows before Show more (T-0131).
const PAGE = 48;

const clean = (alt) => alt.trim().replaceAll("[", "").replaceAll("]", "");

// A stored file's name as people gave it: without the content hash the store puts in front
// (1a2b3c4d5e6f-photo.jpg is photo.jpg) (U-45). The filter still matches the whole name.
const shownName = (name) => name.replace(/^[0-9a-f]{8,64}-(?=.)/u, "");

// The names as the dialog shows them: two stored files with the same name (two uploads of
// photo.jpg) get the start of their hash after it, "photo.jpg · 1a2b3c", so they can be told apart.
const shownNames = (items) => {
  const counts = new Map();
  for (const item of items) {
    const name = shownName(item.name);
    counts.set(name, (counts.get(name) ?? 0) + 1);
  }
  return new Map(
    items.map((item) => {
      const name = shownName(item.name);
      const hash = item.name.slice(0, item.name.length - name.length - 1).slice(0, 6);
      return [item.name, counts.get(name) > 1 && hash ? `${name} · ${hash}` : name];
    }),
  );
};

const files = (n) => `${n} file${n === 1 ? "" : "s"}`;

class WsMediaPicker extends LitElement {
  static properties = {
    items: { state: true },
    query: { state: true },
    limit: { state: true },
    selected: { state: true },
    alt: { state: true },
    altNote: { state: true },
    chosen: { state: true },
    message: { state: true },
  };

  constructor() {
    super();
    this.items = [];
    this.names = new Map();
    this.query = "";
    this.limit = PAGE;
    this.selected = null;
    this.alt = "";
    this.prefilled = "";
    this.altNote = "";
    this.chosen = "";
    this.message = "";
  }

  // Light DOM, the button before the element's own content (the link for pages without JavaScript).
  createRenderRoot() {
    this.renderOptions.renderBefore ??= this.firstChild;
    return this;
  }

  connectedCallback() {
    super.connectedCallback();
    this.fieldMode = this.getAttribute("mode") === "field";
    this.textarea = document.getElementById(this.getAttribute("for") ?? "");
    this.altField = this.fieldMode ? document.getElementById(this.getAttribute("alt-for") ?? "") : null;
    this.form = this.textarea?.form;
    if (!this.textarea || !this.form || this.ready) {
      return;
    }
    this.ready = true;
    this.ids = this.fieldMode ? `${this.textarea.id}-picker` : "media-picker";
    this.heading = this.fieldMode ? "Choose the image" : "Insert image or file";
    // Whether the text has had a cursor: until it has, its selection is at the start, which isn't
    // a place anyone chose (U-43).
    this.textarea.addEventListener("focus", () => {
      this.hadCursor = true;
    });
    // The link to the media page is for pages without JavaScript.
    this.querySelector(".help")?.setAttribute("hidden", "");
  }

  // The editor may move this element into its toolbar: only a real removal drops the dialog.
  disconnectedCallback() {
    super.disconnectedCallback();
    queueMicrotask(() => {
      if (!this.isConnected) {
        this.dialog?.remove();
      }
    });
  }

  render() {
    if (!this.ready) {
      return nothing;
    }
    return html`<button
      type="button"
      class=${this.fieldMode ? "btn small" : ""}
      aria-haspopup="dialog"
      @click=${() => this.open()}
    >${this.fieldMode ? "Choose an image…" : "Insert image or file"}</button>`;
  }

  updated() {
    if (this.dialog) {
      render(this.dialogContent(), this.dialog, { host: this });
    }
  }

  // The stored files matching the filter, the first `limit` of them shown, with Show more for the rest.
  rows() {
    const query = this.query.trim().toLowerCase();
    let matching = 0;
    const rows = this.items.map((item) => {
      const matches = query === "" || item.name.toLowerCase().includes(query);
      matching += matches ? 1 : 0;
      return { item, hidden: !matches || matching > this.limit };
    });
    const shown = rows.filter((row) => !row.hidden).length;
    return { rows, shown, more: matching > this.limit };
  }

  // Divs, not header and footer: inside a dialog those are exposed as the page's banner and
  // content info landmarks (T-0123, NVDA).
  dialogContent() {
    const id = this.ids;
    const { rows, shown, more } = this.rows();
    const count = shown === this.items.length ? files(this.items.length) : `${shown} of ${files(this.items.length)}`;
    return html`
      <form method="dialog" @submit=${this.submitted}>
        <div class="picker-head">
          <h2 id="${id}-heading">${this.heading}</h2>
          <button type="button" class="close" aria-label="Close" @click=${() => this.dialog.close()}>×</button>
        </div>
        <div class="picker-body">
          <p class="notice" role="alert" ?hidden=${!this.message}>${this.message}</p>
          <h3 class="side-label">Upload</h3>
          <div class="picker-upload">
            <label class="drop" for="${id}-file">
              <span><strong>File:</strong> drop it here or choose one</span>
              <span class="chosen">${this.chosen}</span>
              <input id="${id}-file" type="file" name="file" class="visually-hidden" accept=${this.getAttribute("accept") ?? nothing} @change=${this.fileChanged}>
            </label>
            <div class="field">
              <label for="${id}-alt">Description of the image (alt text)</label>
              <input id="${id}-alt" type="text" name="alt" maxlength="300" aria-describedby="${id}-alt-help" .value=${live(this.alt)} @input=${(event) => (this.alt = event.target.value)}>
              <p id="${id}-alt-help" class="help">Required for images: what it shows, for people who can't see it. Choosing a stored image below fills in the description it was uploaded with, when it has one.</p>
              <p class="help alt-note" role="status">${this.altNote}</p>
            </div>
          </div>
          <div class="list-head">
            <h3 class="side-label" id="${id}-stored">Stored files</h3>
            <span class="count" role="status">${count}</span>
            <input type="search" class="pick-filter" placeholder="Filter by name" aria-label="Filter the stored files by name" aria-controls="${id}-grid" autocomplete="off" .value=${live(this.query)} @input=${this.filtered} @keydown=${this.filterKey}>
          </div>
          <ul class="pick-grid" id="${id}-grid" role="list" aria-labelledby="${id}-stored">
            ${rows.map(({ item, hidden }) => html`
              <li ?hidden=${hidden}>
                <button type="button" aria-pressed=${String(item === this.selected)} title=${item.name} @click=${() => this.pick(item)}>
                  <span class="thumb">${item.thumbnail ? html`<img src=${item.thumbnail} alt="" loading="lazy">` : (item.name.split(".").pop()?.toUpperCase() ?? "")}</span>
                  <span class="name">${this.label(item)}</span>
                </button>
              </li>`)}
          </ul>
          <button type="button" class="btn small more" ?hidden=${!more} @click=${this.showMore}>Show more</button>
        </div>
        <div class="picker-foot">
          <button type="button" class="btn cancel" @click=${() => this.dialog.close()}>Cancel</button>
          <button type="submit" class="btn primary">${this.fieldMode ? "Use" : "Insert"}</button>
        </div>
      </form>`;
  }

  // The dialog, made once and rendered at once, so its fields are there to fill (openWithFile).
  ensureDialog() {
    if (this.dialog?.isConnected) {
      return;
    }
    this.dialog = document.createElement("dialog");
    this.dialog.className = "media-picker";
    this.dialog.setAttribute("aria-labelledby", `${this.ids}-heading`);
    document.body.append(this.dialog);
    render(this.dialogContent(), this.dialog, { host: this });
    this.fileInput = this.dialog.querySelector(`#${this.ids}-file`);
    this.altInput = this.dialog.querySelector(`#${this.ids}-alt`);
    this.drop = this.dialog.querySelector(".drop");
    acceptDrops(this.drop, this.fileInput);
    // Back to the button, unless something went into the text: then the text keeps the focus
    // (the close event comes after insert() has focused it) (F-0114).
    this.dialog.addEventListener("close", () => {
      if (this.inserted) {
        this.inserted = false;
        return;
      }
      this.querySelector('button[aria-haspopup="dialog"]')?.focus();
    });
  }

  // Opens the dialog with a file already chosen (dropped on the editor) and asks for its description.
  openWithFile(file) {
    this.open();
    const chosen = new DataTransfer();
    chosen.items.add(file);
    this.fileInput.files = chosen.files;
    this.fileInput.dispatchEvent(new Event("change"));
    this.altInput.focus();
  }

  get token() {
    return this.form.querySelector('input[name="__RequestVerificationToken"]')?.value ?? "";
  }

  open() {
    this.ensureDialog();
    this.message = "";
    this.query = "";
    this.limit = PAGE;
    this.select(null);
    // The card's description so far: kept, unless another image is chosen or one is typed.
    this.alt = this.altField?.value ?? "";
    this.prefilled = this.alt;
    this.dialog.showModal();
    this.load();
  }

  say(message) {
    this.message = message;
  }

  async load() {
    try {
      const response = await fetch(this.getAttribute("list-url"), { credentials: "same-origin", headers: { Accept: "application/json" } });
      if (!response.ok) {
        throw new Error(String(response.status));
      }
      const all = await response.json();
      // A social card is a photo or drawing in a format the sites that show cards read.
      this.items = this.fieldMode ? all.filter((item) => item.isImage && !item.name.endsWith(".svg")) : all;
      this.names = shownNames(this.items);
    } catch {
      this.say("The stored files couldn't be loaded. The media page lists them too.");
    }
  }

  // The stored files filtered by name as it's typed (F-0101); Enter doesn't submit the dialog.
  filtered(event) {
    this.query = event.target.value;
    this.limit = PAGE;
  }

  filterKey(event) {
    if (event.key === "Enter") {
      event.preventDefault();
    }
  }

  // A page of files at a time, and more on request (T-0131). The focus goes to the first file
  // just shown: the button may have gone (F-0119).
  async showMore() {
    const first = this.rows().shown;
    this.limit += PAGE;
    await this.updateComplete;
    this.dialog.querySelectorAll(".pick-grid li:not([hidden]) button")[first]?.focus();
  }

  // A chosen file and a selected stored file exclude each other.
  fileChanged() {
    const file = this.fileInput.files?.[0];
    this.chosen = file?.name ?? "";
    preview(this.drop, file);
    if (file) {
      this.select(null);
    }
  }

  pick(item) {
    this.select(item);
    this.fileInput.value = "";
    this.chosen = "";
    preview(this.drop, null);
  }

  // A stored file's name as the dialog shows it.
  label(item) {
    return this.names.get(item.name) ?? shownName(item.name);
  }

  select(item) {
    this.selected = item;
    // A stored image brings the description it was uploaded with (F-0139), unless one was typed
    // here; what came with the last image chosen gives way to the next one's. The note under the
    // field says which happened, and when the image has none to bring (U-42).
    const own = item?.alt?.trim() ?? "";
    if (item?.isImage && (this.alt.trim() === "" || this.alt === this.prefilled)) {
      this.alt = own;
      this.prefilled = own;
      this.altNote = own
        ? `Filled in with the description ${this.label(item)} was uploaded with. Change it if this place needs another.`
        : `${this.label(item)} has no stored description: describe it above.`;
    } else if (item?.isImage) {
      this.altNote = own
        ? `Your description stays. ${this.label(item)} was uploaded with: “${own}”.`
        : `Your description stays; ${this.label(item)} has none of its own.`;
    } else {
      this.altNote = "";
    }
  }

  // Insert: upload the chosen file, or use the selected stored one.
  submitted(event) {
    event.preventDefault();
    if (this.fileInput.files?.length) {
      this.upload();
    } else if (this.selected) {
      this.choose(this.selected);
    } else {
      this.say("Choose a file to upload, or a stored file.");
    }
  }

  choose(item) {
    if (!item.isImage) {
      this.insert(item.markdown);
      return;
    }
    const alt = clean(this.alt);
    if (!alt) {
      this.say("Describe the image first (alt text).");
      this.altInput.focus();
      return;
    }
    if (this.fieldMode) {
      this.fill(item.path, alt);
      return;
    }
    this.insert(`![${alt}](${item.path})`);
  }

  // Field mode: the image's address and its description go into the page's two fields, which tell
  // the card preview (editor-form.js) and the leave check that they changed.
  fill(path, alt) {
    this.textarea.value = path;
    if (this.altField) {
      this.altField.value = alt;
      this.altField.dispatchEvent(new Event("input", { bubbles: true }));
    }
    this.textarea.dispatchEvent(new Event("input", { bubbles: true }));
    this.textarea.dispatchEvent(new Event("change", { bubbles: true }));
    this.alt = "";
    this.dialog.close();
  }

  async upload() {
    if (this.uploading) {
      return;
    }
    const body = new FormData();
    body.set("file", this.fileInput.files[0]);
    body.set("alt", this.alt);
    body.set("__RequestVerificationToken", this.token);
    this.say("Uploading…");
    // One upload at a time: a second click would upload and insert it twice (F-0119).
    this.uploading = true;
    try {
      const response = await fetch(this.getAttribute("upload-url"), {
        method: "POST",
        body,
        credentials: "same-origin",
        headers: { Accept: "application/json" },
      });
      if (response.redirected) {
        // Sent to the sign-in page: the session ended, nothing was uploaded (F-0114).
        this.say("You're signed out: sign in again in another tab, then upload again.");
        return;
      }
      const result = await response.json().catch(() => null);
      if (!response.ok || !result) {
        this.say(result?.error ?? "The upload failed.");
        return;
      }
      this.say("");
      this.fileInput.value = "";
      this.chosen = "";
      preview(this.drop, null);
      if (this.fieldMode) {
        this.fill(result.path, clean(this.alt));
      } else {
        this.insert(result.markdown);
      }
    } catch {
      this.say("The upload failed. Check the connection and try again.");
    } finally {
      this.uploading = false;
    }
  }

  // Puts the Markdown at the cursor, or where it last was, as a paragraph of its own: a blank line
  // before and after unless it's at the start or there's one already. Text that has never had a
  // cursor gets it at the end, not glued to the start of its first paragraph (U-43). Tells the
  // editor the text changed.
  insert(markdown) {
    const { textarea } = this;
    const { value } = textarea;
    const [start, end] = this.hadCursor ? [textarea.selectionStart, textarea.selectionEnd] : [value.length, value.length];
    const head = value.slice(0, start);
    const tail = value.slice(end);
    const lead = head === "" || head.endsWith("\n\n") ? "" : head.endsWith("\n") ? "\n" : "\n\n";
    const trail = tail.startsWith("\n\n") ? "" : tail.startsWith("\n") ? "\n" : "\n\n";
    textarea.setRangeText(lead + markdown + trail, start, end, "end");
    this.hadCursor = true;
    textarea.dispatchEvent(new Event("input", { bubbles: true }));
    this.alt = "";
    this.inserted = true;
    this.dialog.close();
    textarea.focus();
  }
}

if (!customElements.get("ws-media-picker")) {
  customElements.define("ws-media-picker", WsMediaPicker);
}
