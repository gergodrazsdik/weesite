// <ws-menu-editor>: orders the menu page's rows by dragging a row's number, or with Move up and
// Move down buttons (the keyboard and single-pointer way, WCAG 2.5.7). Without JavaScript each row
// has a Position field; this hides those fields and renumbers them from the rows' order, so the
// form posts the same thing either way.
//
// Markup: <ws-menu-editor> around an <ol> whose <li> rows each hold a fieldset with a legend and
// a .menu-position field containing the position input. Its texts are the element's data
// attributes, written by the page from its resources (T-0222).
//
// Written with Lit (T-0228), in the light DOM: the rows' order, their numbers and positions, the
// move and remove buttons, the preview and the status line render from the editor's state. The
// rows are the server's, with their fields, so the form posts the same names and values; lit-html
// puts them in the state's order, as it renders the nodes it's given.
//
// Leaving with unsaved changes asks first, as the editor does (F-0335, leave-check.js): the
// form's fields once the rows are numbered, so moving an item and back isn't a change. A page the
// server rendered after a failed save (data-unsaved) counts as changed.
import { LitElement, html, nothing, render } from "lit";
import { askBeforeLeaving } from "./leave-check.js";
import { addressField, dropIndex, hasItem, moved, nextItem, previewLabels } from "./menu-rows.js";
import { fill } from "../texts.js";

// A row's fields as values, for menu-rows.js.
const valuesOf = ({ fields }) => ({
  label: fields.label?.value ?? "",
  target: fields.target?.value ?? "",
  address: fields.address?.value ?? "",
  addressDisabled: fields.address?.disabled ?? false,
});

class WsMenuEditor extends LitElement {
  static properties = {
    rows: { state: true },
    message: { state: true },
  };

  constructor() {
    super();
    this.rows = [];
    this.message = "";
    this.dragging = null;
  }

  // Light DOM, the status line after the element's content.
  createRenderRoot() {
    return this;
  }

  connectedCallback() {
    super.connectedCallback();
    this.list = this.querySelector("ol");
    if (!this.list || this.ready) {
      return;
    }
    this.ready = true;
    this.preview = this.querySelector(".menu-preview ul");
    // The preview renders from the rows from now on.
    this.preview?.replaceChildren();
    this.rows = [...this.list.children].map((li) => this.row(li));

    // The fields are the server's: what's typed or chosen in them re-renders the rows. A row
    // filled in or emptied gets or loses its buttons (U-57).
    this.addEventListener("input", () => this.requestUpdate());
    this.addEventListener("change", (event) => this.changed(event));
    this.addEventListener("pointerdown", (event) => this.hold(event, true));
    this.addEventListener("pointerup", (event) => this.hold(event, false));
    this.addEventListener("dragstart", (event) => this.dragStart(event));
    this.addEventListener("dragover", (event) => this.dragOver(event));
    this.addEventListener("drop", (event) => {
      if (this.list.contains(event.target)) {
        event.preventDefault();
      }
    });
    this.addEventListener("dragend", () => this.dragEnd());

    const form = this.closest("form");
    if (form) {
      this.updateComplete.then(() => askBeforeLeaving(form, { unsaved: this.dataset.unsaved === "true" }));
    }
  }

  // A text from the element's data attributes, its {0}, {1} filled with the values.
  text(name, ...values) {
    return fill(this.dataset[name], ...values);
  }

  // A row: its elements, found once, and what was typed in its address before a target was chosen.
  row(li) {
    const fields = {
      label: li.querySelector('input[name$=".Label"]'),
      target: li.querySelector("select"),
      address: li.querySelector('input[name$=".Href"]'),
      position: li.querySelector(".menu-position input"),
    };
    li.querySelector(".menu-position")?.setAttribute("hidden", "");
    // The row's number is the grip: the row can be dragged only while it's held, so the fields in
    // it keep working as usual. The number renders from the row's place.
    const grip = li.querySelector(".num");
    if (grip) {
      grip.classList.add("drag-handle");
      grip.title = this.dataset.drag ?? "";
      grip.replaceChildren();
    }
    const row = { li, fieldset: li.querySelector("fieldset"), grip, legend: li.querySelector("legend")?.textContent ?? "", fields, typed: "" };
    if (fields.target && fields.address) {
      // The server shows a target's address already: that isn't something typed.
      row.typed = fields.target.value === "" ? fields.address.value : "";
      fields.address.disabled = fields.target.value !== "";
      this.showTarget(row);
    }
    return row;
  }

  rowOf(node) {
    const li = node?.closest?.(".menu-rows > li");
    return this.rows.find((row) => row.li === li);
  }

  // Whether each row, in order, has an item: a label, a target or an address typed.
  filled() {
    return this.rows.map((row) => hasItem(valuesOf(row)));
  }

  // The address field shows where the chosen target goes, or what was typed (T-0156).
  showTarget(row) {
    const { target, address } = row.fields;
    const shown = addressField({
      target: target.value,
      chosen: target.selectedOptions[0]?.dataset.address,
      address: address.value,
      disabled: address.disabled,
      typed: row.typed,
    });
    address.value = shown.value;
    address.disabled = shown.disabled;
    address.placeholder = shown.placeholder;
    row.typed = shown.typed;
  }

  changed(event) {
    const row = this.rowOf(event.target);
    if (row?.fields.address && event.target === row.fields.target) {
      this.showTarget(row);
    }
    this.requestUpdate();
  }

  render() {
    return this.ready ? html`<p class="visually-hidden" role="status">${this.message}</p>` : nothing;
  }

  // The server's rows in the state's order, numbered, with their buttons, and the preview.
  updated() {
    if (!this.ready) {
      return;
    }
    const filled = this.filled();
    this.rows.forEach((row, index) => {
      if (row.fields.position) {
        row.fields.position.value = String(index + 1);
      }
      if (row.grip) {
        render(String(index + 1), row.grip);
      }
      if (row.fieldset) {
        render(this.buttons(row, index, filled), row.fieldset, { host: this });
      }
    });
    render(this.rows.map((row) => row.li), this.list);
    if (this.preview) {
      render(previewLabels(this.rows.map((row) => row.fields.label?.value)).map((label) => html`<li>${label}</li>`), this.preview);
    }
  }

  // Only rows with an item have buttons (U-57); the first item can't move up, the last can't move
  // down. Each button is named after its item, as Media's "Archive <file>" (rather than a list of
  // "Remove" or "Move up"; F-0334): by its label, or its place when it has none yet. Hiding the
  // focused button would drop the focus to the page: it stays until it's gone. An arrow for the
  // eye, the name for assistive technology.
  buttons(row, index, filled) {
    const item = filled[index];
    const focused = row.fieldset.querySelector(".menu-move")?.contains(document.activeElement) ?? false;
    const label = row.fields.label?.value.trim();
    const named = (name) => (label ? this.text(`${name}Named`, label) : this.text(`${name}Item`, String(index + 1)));
    const move = (step, name) =>
      html`<button type="button" data-step=${String(step)} ?disabled=${!item || nextItem(filled, index, step) < 0} @click=${(event) => this.move(row, step, event.currentTarget)}><span aria-hidden="true">${step < 0 ? "↑" : "↓"}</span><span class="visually-hidden">${named(name)}</span></button>`;
    return html`<div class="menu-move" ?hidden=${!item && !focused}>${move(-1, "moveUp")}${move(1, "moveDown")}<button type="button" class="menu-remove" data-remove @click=${() => this.remove(row)}><span aria-hidden="true">×</span><span class="visually-hidden">${named("remove")}</span></button></div>`;
  }

  announce(row) {
    this.message = this.text("position", row.fields.label?.value || row.legend, String(this.rows.indexOf(row) + 1), String(this.rows.length));
  }

  // The next item up or down, past empty rows.
  async move(row, step, button) {
    const from = this.rows.indexOf(row);
    const to = nextItem(this.filled(), from, step);
    if (to < 0) {
      return;
    }
    this.rows = moved(this.rows, from, to);
    await this.updateComplete;
    // At the top or the bottom, the pressed button is disabled now and can't hold the focus: the
    // row's other move button takes it, rather than the page (F-0248).
    const other = row.fieldset.querySelector(`.menu-move button[data-step="${-step}"]`);
    (button.disabled && other && !other.disabled ? other : button).focus();
    this.announce(row);
  }

  // Remove empties the row (U-57), which saving drops; the focus stays in it, on its label, and
  // what happened is said. What was typed in its address goes too.
  remove(row) {
    const { label, target, address } = row.fields;
    const name = label?.value.trim() || row.legend;
    if (label) {
      label.value = "";
    }
    if (target) {
      target.value = "";
    }
    row.typed = "";
    if (target && address) {
      this.showTarget(row);
    }
    if (address) {
      address.value = "";
    }
    label?.focus();
    this.message = this.text("removed", name);
    this.requestUpdate();
  }

  hold(event, held) {
    if (event.target.closest?.(".drag-handle")) {
      const row = this.rowOf(event.target);
      if (row) {
        row.li.draggable = held;
      }
    }
  }

  dragStart(event) {
    const row = this.rowOf(event.target);
    if (!row) {
      return;
    }
    if (!row.li.draggable) {
      event.preventDefault();
      return;
    }
    this.dragging = row;
    row.li.classList.add("dragging");
    event.dataTransfer.effectAllowed = "move";
    event.dataTransfer.setData("text/plain", "");
  }

  // While dragging, the row moves to where the pointer is: above a row's middle goes before it.
  dragOver(event) {
    const row = this.dragging;
    if (!row || !this.list.contains(event.target)) {
      return;
    }
    event.preventDefault();
    event.dataTransfer.dropEffect = "move";
    const over = this.rowOf(event.target);
    if (!over || over === row) {
      return;
    }
    const box = over.li.getBoundingClientRect();
    const from = this.rows.indexOf(row);
    const to = dropIndex(from, this.rows.indexOf(over), event.clientY < box.top + box.height / 2);
    if (to !== from) {
      this.rows = moved(this.rows, from, to);
    }
  }

  dragEnd() {
    const row = this.dragging;
    if (!row) {
      return;
    }
    row.li.draggable = false;
    row.li.classList.remove("dragging");
    this.dragging = null;
    this.announce(row);
  }
}

if (!customElements.get("ws-menu-editor")) {
  customElements.define("ws-menu-editor", WsMenuEditor);
}
