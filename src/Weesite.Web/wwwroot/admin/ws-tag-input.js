// <ws-tag-input>: a post's tags as removable labels (#web ×), with suggestions from the tags
// already in use. Without JavaScript the element shows its content: the comma-separated field,
// which the form posts. With it, that field stays in the form, hidden, and holds the value; an
// entry and the labels take its place. Enter or a comma adds what's typed (text with commas, as
// pasted, is several tags), and Backspace in the empty entry removes the last tag.
//
// Markup (Edit.razor): <ws-tag-input data-label data-placeholder data-added data-removed
// data-remove> around a <label>, the field and its <datalist>, whose options carry each tag's
// colour class (data-colour).
//
// Written with Lit (T-0228), in the light DOM right after the field, so the admin's styles apply:
// the labels render from the field's value, also when something else sets it (ws-md-editor
// restoring a kept copy says so with an input event). The entry is never replaced, so it keeps the
// focus and the next tag can be typed straight away (F-0090). Its texts are the element's data
// attributes, written by the page from its resources (T-0222).
import { LitElement, html, nothing } from "lit";
import { live } from "lit/directives/live.js";

const fill = (template, ...values) => values.reduce((text, value, index) => text.replace(`{${index}}`, () => value ?? ""), template ?? "");

// As the server takes tags: lowercase, composed, spaces as hyphens, without a # (F-0091 L1).
const tagOf = (text) => text.trim().replace(/^#/u, "").normalize("NFC").toLowerCase().replace(/\s+/gu, "-");

class WsTagInput extends LitElement {
  static properties = {
    draft: { state: true },
    // Which tag went in or out, for screen readers (F-0091 L29).
    said: { state: true },
  };

  constructor() {
    super();
    this.draft = "";
    this.said = "";
  }

  // Light DOM, after the field: the labels with the entry, then the live region.
  createRenderRoot() {
    this.renderOptions.renderBefore ??= this.field?.nextSibling ?? null;
    return this;
  }

  connectedCallback() {
    if (!this.ready) {
      this.setUp();
    }
    super.connectedCallback();
  }

  // Once, before the first render: the field the server rendered hands its place to the entry.
  setUp() {
    this.field = this.querySelector("input");
    if (!this.field) {
      return;
    }
    this.ready = true;
    this.entryId = `${this.field.id}-entry`;
    this.list = this.field.getAttribute("list") ?? "";
    this.describedBy = this.field.getAttribute("aria-describedby") ?? "";
    // A tag error marks the field the server rendered; the visible entry carries it now, and the
    // notice's "Go to field" link leads to it (F-0119).
    this.invalid = this.field.getAttribute("aria-invalid") === "true";
    this.colours = new Map([...this.querySelectorAll("datalist option")].map((option) => [option.value, option.dataset.colour ?? ""]));
    const label = this.querySelector("label");
    if (label) {
      label.htmlFor = this.entryId;
      label.textContent = this.dataset.label ?? "";
    }
    for (const link of document.querySelectorAll(`a[href="#${this.field.id}"]`)) {
      link.setAttribute("href", `#${this.entryId}`);
    }
    this.field.hidden = true;
    this.field.removeAttribute("list");
    this.field.addEventListener("input", () => this.requestUpdate());
  }

  get tags() {
    return this.field.value.split(",").map((t) => t.trim()).filter(Boolean);
  }

  // The field's input event draws the labels again, and tells the editor's autosave and leave
  // check that it changed.
  set tags(tags) {
    this.field.value = [...new Set(tags)].join(", ");
    this.field.dispatchEvent(new Event("input", { bubbles: true }));
  }

  get entry() {
    return this.querySelector(".chips > input");
  }

  // No spaces between the elements: the labels and the entry share a wrapping row.
  render() {
    if (!this.ready) {
      return nothing;
    }
    return html`<div class="chips">${this.tags.map((tag) => this.chip(tag))}<input
        type="text"
        id=${this.entryId}
        placeholder=${this.dataset.placeholder ?? ""}
        autocomplete="off"
        list=${this.list}
        aria-describedby=${this.describedBy}
        aria-invalid=${this.invalid ? "true" : nothing}
        .value=${live(this.draft)}
        @input=${(event) => (this.draft = event.target.value)}
        @keydown=${this.keydown}
        @blur=${(event) => this.add(event.target.value)}
      ></div><span class="visually-hidden" role="status">${this.said}</span>`;
  }

  chip(tag) {
    const colour = this.colours.get(tag) ?? "";
    return html`<span class=${`tag ${colour}`.trim()}>#${tag}<button type="button" aria-label=${fill(this.dataset.remove, tag)} @click=${() => this.drop(tag)}>×</button></span>`;
  }

  keydown(event) {
    if (event.key === "Enter" || event.key === ",") {
      event.preventDefault();
      this.add(event.target.value);
    } else if (event.key === "Backspace" && event.target.value === "") {
      const tags = this.tags;
      const removed = tags.pop();
      this.tags = tags;
      if (removed) {
        this.said = fill(this.dataset.removed, `#${removed}`);
      }
    }
  }

  // Text with commas, as pasted, is several tags (F-0119). The entry is emptied either way.
  add(text) {
    const added = text
      .split(",")
      .map(tagOf)
      .filter((tag) => tag && !this.tags.includes(tag));
    this.draft = "";
    this.requestUpdate();
    if (added.length > 0) {
      this.tags = [...this.tags, ...added];
      this.said = fill(this.dataset.added, added.map((tag) => `#${tag}`).join(", "));
    }
  }

  drop(tag) {
    this.tags = this.tags.filter((t) => t !== tag);
    this.said = fill(this.dataset.removed, `#${tag}`);
    this.entry?.focus();
  }
}

if (!customElements.get("ws-tag-input")) {
  customElements.define("ws-tag-input", WsTagInput);
}
