// The Markdown editor's autosave (ws-md-editor.js, T-0228): keeps unsaved text in this browser and
// offers it back after a crash or a closed tab, in a bar above the editor.

import { html, nothing, render } from "lit";
import { readJson, remove, writeJson } from "../stored.js";
import { fill } from "../texts.js";
import { debounce, dropAfterSave } from "./md-kept.js";

// The title, summary and tags are kept with the text (F-0091 L20).
const KEPT_FIELDS = ["Form.Title", "Form.Summary", "Form.Tags"];

// A time as the admin shows the others (saved at, versions; F-0050): in the site's time zone and
// clock from the form's data-time-zone and data-clock (T-0157), such as 2026-11-10 17:33, or
// 2026-11-10 16:33 UTC without a zone. Null for a time it can't read.
const stamp = (iso) => {
  const at = new Date(iso);
  if (Number.isNaN(at.getTime())) {
    return null;
  }

  const utc = `${at.toISOString().slice(0, 16).replace("T", " ")} UTC`;
  const host = document.querySelector("[data-time-zone]");
  const zone = host?.dataset.timeZone || "UTC";
  const twelve = host?.dataset.clock === "12h";
  if (zone === "UTC" && !twelve) {
    return utc;
  }

  try {
    const parts = Object.fromEntries(
      new Intl.DateTimeFormat("en-US", {
        timeZone: zone,
        year: "numeric",
        month: "2-digit",
        day: "2-digit",
        hour: twelve ? "numeric" : "2-digit",
        minute: "2-digit",
        hourCycle: twelve ? "h12" : "h23",
      })
        .formatToParts(at)
        .map((part) => [part.type, part.value]),
    );
    const time = twelve ? `${parts.hour}:${parts.minute} ${parts.dayPeriod}` : `${parts.hour}:${parts.minute}`;
    return `${parts.year}-${parts.month}-${parts.day} ${time}${zone === "UTC" ? " UTC" : ""}`;
  } catch {
    return utc;
  }
};

// Entries from before the fields were kept have text only.
const same = (a, b) => a.text === b.text && KEPT_FIELDS.every((name) => (a.fields?.[name] ?? b.fields[name]) === b.fields[name]);

const empty = (entry, initial) =>
  entry.text.trim() === "" && KEPT_FIELDS.every((name) => (entry.fields?.[name] ?? initial.fields[name]) === initial.fields[name]);

export class MdAutosave {
  /**
   * @param {HTMLElement} editor The <ws-md-editor>, with its storage-key, saved and created-key attributes and its texts.
   * @param {HTMLTextAreaElement} textarea Its text, in a form with the item's Form.ETag.
   */
  constructor(editor, textarea) {
    this.editor = editor;
    this.textarea = textarea;
    this.form = textarea.form;
    this.key = editor.getAttribute("storage-key");
  }

  get version() {
    return this.form.querySelector('input[name="Form.ETag"]');
  }

  start() {
    if (!this.key) {
      return;
    }
    // Just saved, unchanged saves included: what was kept before the save is what was saved
    // (F-0330). What was kept since, at the new version, stays: a reload of this address mustn't
    // lose it (F-0110).
    const etag = this.version?.value ?? "";
    if (this.editor.hasAttribute("saved") && dropAfterSave(readJson(this.key), etag)) {
      remove(this.key);
    }
    // The first save of a new item: its text was kept under "new post" or "new page" until now,
    // and would otherwise be offered on the next new item (F-0050).
    const created = this.editor.getAttribute("created-key");
    if (created) {
      remove(created);
    }

    // Text kept from an earlier version (saved since in another tab or by an app) is offered too,
    // said as such (F-0110).
    const initial = this.snapshot();
    const stored = readJson(this.key);
    if (stored && !same(stored, initial) && !empty(stored, initial)) {
      this.offer(stored, stored.etag !== etag);
    }

    // Nothing to keep when it's what the page loaded with, or only cleared text (F-0091 L21).
    // Submitted marks the copy as the one a save sent, which the page the save leads to drops.
    const keep = (submitted = false) => {
      const now = this.snapshot();
      if (same(now, initial) || empty(now, initial)) {
        remove(this.key);
        this.markKept(false);
      } else {
        // The version the text is saved against: an earlier one once kept text is restored.
        const version = this.version?.value ?? etag;
        this.markKept(writeJson(this.key, { ...now, etag: version, at: new Date().toISOString(), ...(submitted ? { submitted } : {}) }));
      }
    };
    const save = debounce(keep, 800);
    this.form.addEventListener("input", (event) => {
      if (event.target === this.textarea || KEPT_FIELDS.includes(event.target.name)) {
        save();
      }
    });
    // Leaving, or the tab hidden (a phone may close it unseen), within the 800 ms: written at once,
    // or an edit made just before is lost (F-0329).
    window.addEventListener("pagehide", () => save.flush());
    document.addEventListener("visibilitychange", () => {
      if (document.visibilityState === "hidden") {
        save.flush();
      }
    });
    // The form's own submit, a save: the copy holds what it sends, marked so (F-0330). A dialog's
    // form inside it (Insert a table) submits too, and the event bubbles up.
    this.form.addEventListener("submit", (event) => {
      if (event.target !== this.form) {
        return;
      }
      save.cancel();
      keep(true);
    });
  }

  // Says whether a copy of the unsaved changes is kept in this browser: the top bar's note reads it
  // when the event comes (editor-form.js, U-41).
  markKept(kept) {
    if (kept) {
      this.editor.dataset.kept = "true";
    } else {
      delete this.editor.dataset.kept;
    }
    this.editor.dispatchEvent(new Event("ws-kept", { bubbles: true }));
  }

  keptFields() {
    return KEPT_FIELDS.map((name) => this.form.querySelector(`[name="${name}"]`)).filter(Boolean);
  }

  snapshot() {
    return { text: this.textarea.value, fields: Object.fromEntries(this.keptFields().map((f) => [f.name, f.value])) };
  }

  // The bar offering the kept text back: Restore, or Discard, which asks first (U-45), as the kept
  // text can't be brought back. The question and its answer take the bar's place rather than
  // removing it, so the toolbar under it doesn't move under the mouse.
  offer(stored, earlier) {
    this.stored = stored;
    this.earlier = earlier;
    this.bar = document.createElement("div");
    this.bar.className = "notice restore";
    this.step = "offer";
    // The message is its own live region, put in empty and filled once it's on the page: a region
    // born with its text isn't announced (F-0248, as F-0224).
    this.message = "";
    this.editor.before(this.bar);
    this.draw();
    const when = stamp(stored.at) ?? this.editor.dataset.keptEarlierTime;
    this.note = `${fill(earlier ? this.editor.dataset.keptEarlier : this.editor.dataset.keptNote, when)} `;
    setTimeout(() => this.draw({ message: this.note }), 250);
  }

  // Draws the bar in a step ("offer", "ask" or "done") with a message, and focuses its button.
  draw({ step = this.step, message = this.message, focus } = {}) {
    this.step = step;
    this.message = message;
    const words = this.editor.dataset;
    const button = (label, onClick) => html`<button type="button" @click=${onClick}>${label ?? ""}</button>`;
    const buttons = {
      offer: html`${button(words.keptRestore, () => this.restore())} ${button(words.keptDiscard, () => this.ask())}`,
      ask: html`${button(words.keptKeepThem, () => this.draw({ step: "offer", message: this.note, focus: 1 }))} ${button(words.keptDiscardThem, () => this.discard())}`,
    }[step];
    render(html`<span role="status">${message}</span>${buttons ?? nothing}`, this.bar);
    if (focus !== undefined) {
      this.bar.querySelectorAll("button")[focus]?.focus();
    }
  }

  // Text made to an earlier version is saved against that version, so the save meets the newer
  // one as a conflict and offers the merge, rather than replacing it (F-0248).
  restore() {
    const { stored, earlier, version } = this;
    if (earlier && version && typeof stored.etag === "string") {
      version.value = stored.etag;
    }
    for (const field of this.keptFields()) {
      if (typeof stored.fields?.[field.name] === "string") {
        field.value = stored.fields[field.name];
        // The input event also redraws the tags' labels (ws-tag-input listens for it).
        field.dispatchEvent(new Event("input", { bubbles: true }));
      }
    }
    this.textarea.value = stored.text;
    this.textarea.dispatchEvent(new Event("input", { bubbles: true }));
    this.bar.remove();
    this.textarea.focus();
  }

  // The question, at least as tall as the bar is now, with the safe answer first, as everywhere in
  // the admin (U-01), and focused.
  ask() {
    this.bar.style.setProperty("min-block-size", `${this.bar.getBoundingClientRect().height}px`);
    this.draw({ step: "ask", message: `${this.editor.dataset.keptDiscardQuestion ?? ""} `, focus: 0 });
  }

  // The bar held the focus: give it to the text rather than the page (F-0119), with the cursor at
  // its end. Left at the start, where focusing puts it, an image inserted next would go there,
  // glued to the first paragraph (U-43). The page stays where it is, not scrolled to the cursor:
  // the toolbar stays under the mouse.
  discard() {
    remove(this.key);
    this.draw({ step: "done", message: this.editor.dataset.keptDiscarded ?? "" });
    const end = this.textarea.value.length;
    this.textarea.setSelectionRange(end, end);
    this.textarea.focus({ preventScroll: true });
  }
}
