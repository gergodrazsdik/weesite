// <ws-theme-editor>: enhances the theme page (brief, Theme editor). Without JavaScript the page is
// hex fields, a Check button and a contrast table rendered by the server. This adds a colour
// picker beside each field, updates the contrast table as colours change (the same pairs and
// minimums as the server, from the table's rows), and shows a sample of both palettes. Colours are
// set through the CSSOM, which the strict CSP allows; no inline styles.
//
// Markup: <ws-theme-editor> around fieldsets[data-mode] holding inputs[data-token][data-default],
// and a table whose rows carry data-mode, data-fg, data-bg and data-min. Its texts are the
// element's data attributes, written by the page from its resources (T-0222).
//
// Written with Lit (T-0228), in the light DOM: the pickers, the samples, the contrast table's rows
// and its summary render from the fields' colours. The fields are the server's, so the form posts
// the same names and values; the colour arithmetic is in theme-colours.js.
import { LitElement, html, nothing, render } from "lit";
import { live } from "lit/directives/live.js";
import { colourOf, contrast, minimumText, pickerColour, ratioText } from "./theme-colours.js";

const MODES = ["light", "dark"];

const format = (template, ...values) => values.reduce((text, value, index) => text.replace(`{${index}}`, () => value ?? ""), template ?? "");

// A text with {0}, {1} standing for parts, as the parts to render: "Body text with {0} and {1}."
// around a link and a code.
const parts = (template, ...values) =>
  (template ?? "").split(/(\{\d+\})/u).filter(Boolean).map((part) => (/^\{\d+\}$/u.test(part) ? (values[Number(part.slice(1, -1))] ?? "") : part));

class WsThemeEditor extends LitElement {
  constructor() {
    super();
    this.fields = [];
    this.checks = [];
    this.colours = {};
    this.results = [];
  }

  // Light DOM; a sample without a mode card of its own goes in a preview after the modes.
  createRenderRoot() {
    this.renderOptions.renderBefore ??= this.querySelector(".theme-modes")?.nextSibling ?? undefined;
    return this;
  }

  connectedCallback() {
    super.connectedCallback();
    if (this.ready) {
      return;
    }
    this.ready = true;
    this.fields = [...this.querySelectorAll("input[data-token]")].map((input) => {
      const card = input.closest("fieldset");
      const label = input.labels?.[0]?.textContent?.trim() ?? input.dataset.token;
      return {
        input,
        mode: card?.dataset.mode ?? "",
        token: input.dataset.token,
        label: this.text("picker", label, card?.querySelector("legend")?.textContent?.trim() ?? ""),
        shown: pickerColour(input.value, input.dataset.default),
        // The picker goes right after the field. lit-html keeps a render's place on what it's
        // rendered before, so that stays the same node.
        before: input.nextSibling ?? undefined,
      };
    });
    this.cards = Object.fromEntries(MODES.map((mode) => [mode, this.querySelector(`fieldset[data-mode="${mode}"]`)]));

    // The table's rows and summary render from the colours from now on: each row keeps the
    // server's pair, minimum and names.
    const rows = [...this.querySelectorAll("tr[data-fg]")];
    this.table = rows[0]?.parentElement;
    this.checks = rows.map((row) => {
      const cells = row.querySelectorAll("td");
      return { ...row.dataset, minimum: Number(row.dataset.min), modeName: cells[0]?.textContent ?? "", pairName: cells[1]?.textContent ?? "" };
    });
    this.table?.replaceChildren();
    this.summary = this.querySelector("[data-summary]");
    this.summary?.replaceChildren();

    this.addEventListener("input", (event) => this.typed(event.target));
  }

  // A text from the element's data attributes, its {0}, {1} filled with the values.
  text(name, ...values) {
    return format(this.dataset[name], ...values);
  }

  // A colour typed in a field: its picker follows while it's a colour, or the default when it's emptied.
  typed(input) {
    const field = this.fields.find((each) => each.input === input);
    if (field) {
      field.shown = pickerColour(input.value, input.dataset.default, field.shown);
      this.requestUpdate();
    }
  }

  // A colour picked: it goes in the field.
  picked(field, value) {
    field.input.value = value;
    field.shown = value;
    this.requestUpdate();
  }

  // The colours in effect, by mode and token (each field's, or its default), and each pair's
  // contrast with them.
  willUpdate() {
    this.colours = Object.fromEntries(MODES.map((mode) => [mode, {}]));
    for (const { input, mode, token } of this.fields) {
      (this.colours[mode] ??= {})[token] = colourOf(input.value, input.dataset.default);
    }
    this.results = this.checks.map((check) => {
      const value = contrast(this.colour(check.mode, check.fg), this.colour(check.mode, check.bg));
      return { ...check, value, passes: value >= check.minimum };
    });
  }

  colour(mode, token) {
    return this.colours[mode]?.[token] ?? "#000000";
  }

  render() {
    const loose = MODES.filter((mode) => !this.cards?.[mode]);
    return this.ready && loose.length > 0 && this.querySelector(".theme-modes")
      ? html`<section class="theme-preview" aria-label=${this.text("preview")}>${loose.map((mode) => this.sample(mode))}</section>`
      : nothing;
  }

  // Each mode's sample goes into its own card when there is one.
  sample(mode) {
    const link = html`<a href="#" @click=${(event) => event.preventDefault()}>${this.text("sampleLink")}</a>`;
    const code = html`<code>${this.text("sampleCode")}</code>`;
    return html`<div class="theme-sample" data-mode=${mode}><p class="sample-heading">${this.text(mode)}</p><p>${parts(this.dataset.sampleText, link, code)}</p><p class="sample-muted">${this.text("sampleMuted")}</p><p class="sample-card">${this.text("sampleCard")}</p></div>`;
  }

  check({ mode, fg, bg, min, minimum, modeName, pairName, value, passes }) {
    return html`<tr class=${passes ? nothing : "fails"} data-mode=${mode} data-fg=${fg} data-bg=${bg} data-min=${min}><td>${modeName}</td><td>${pairName}</td><td>${ratioText(value)} (${this.text("minimum", minimumText(minimum))})</td><td><span class="pill ${passes ? "published" : "fails"}">${this.text(passes ? "pass" : "fail")}</span></td></tr>`;
  }

  updated() {
    if (!this.ready) {
      return;
    }
    for (const field of this.fields) {
      const picker = html`<input type="color" class="theme-picker" aria-label=${field.label} .value=${live(field.shown)} @input=${(event) => this.picked(field, event.target.value)}>`;
      render(picker, field.input.parentElement, { host: this, renderBefore: field.before });
    }
    for (const mode of MODES) {
      if (this.cards[mode]) {
        render(this.sample(mode), this.cards[mode], { host: this });
      }
    }
    // Custom properties through the CSSOM: a style attribute would break the CSP.
    for (const sample of this.querySelectorAll(".theme-sample")) {
      for (const [token, colour] of Object.entries(this.colours[sample.dataset.mode] ?? {})) {
        sample.style.setProperty(`--sample-${token}`, colour);
      }
    }

    if (this.table) {
      render(this.results.map((result) => this.check(result)), this.table, { host: this });
    }
    if (this.summary) {
      const failing = this.results.filter((result) => !result.passes).length;
      const total = this.results.length;
      render(failing === 0 ? this.text("summaryPass", String(total)) : this.text("summaryFail", String(failing), String(total)), this.summary);
      this.summary.classList.toggle("fails", failing > 0);
    }
  }
}

if (!customElements.get("ws-theme-editor")) {
  customElements.define("ws-theme-editor", WsThemeEditor);
}
