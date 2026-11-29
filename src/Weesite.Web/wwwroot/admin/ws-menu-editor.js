// <ws-menu-editor>: orders the menu page's rows by dragging a row's number, or with Move up and
// Move down buttons (the keyboard and single-pointer way, WCAG 2.5.7). Without JavaScript each row
// has a Position field; this hides those fields and renumbers them from the rows' order, so the
// form posts the same thing either way.
//
// Markup: <ws-menu-editor> around an <ol> whose <li> rows each hold a fieldset with a legend and
// a .menu-position field containing the position input. Its texts are the element's data
// attributes, written by the page from its resources (T-0222).

const fill = (template, ...values) => values.reduce((text, value, index) => text.replace(`{${index}}`, () => value ?? ""), template ?? "");

import { hasItem, nextItem, previewLabels } from "./menu-rows.js";

class WsMenuEditor extends HTMLElement {
  connectedCallback() {
    this.list = this.querySelector("ol");
    if (!this.list || this.status) {
      return;
    }

    this.status = document.createElement("p");
    this.status.className = "visually-hidden";
    this.status.setAttribute("role", "status");
    this.append(this.status);

    for (const row of this.rows) {
      row.querySelector(".menu-position")?.setAttribute("hidden", "");
      const buttons = document.createElement("div");
      buttons.className = "menu-move";
      buttons.append(this.button(this.dataset.moveUp ?? "", row, -1), this.button(this.dataset.moveDown ?? "", row, 1), this.removeButton(row));
      row.querySelector("fieldset")?.append(buttons);

      // An address is typed only when the item goes to neither the blog, the contact form nor a
      // page; otherwise the field shows where that goes (T-0156), and what was typed comes back
      // when the row goes back to "The address below".
      const target = row.querySelector("select");
      const address = row.querySelector('input[name$=".Href"]');
      if (target && address) {
        let typed = target.value === "" ? address.value : "";
        // Remove empties the row: what was typed goes too.
        row.clearTyped = () => {
          typed = "";
        };
        const sync = () => {
          const chosen = target.selectedOptions[0]?.dataset.address;
          if (target.value === "") {
            if (address.disabled) {
              address.value = typed;
            }
            address.disabled = false;
            address.placeholder = "/tags";
          } else {
            if (!address.disabled) {
              typed = address.value;
            }
            address.disabled = true;
            address.value = chosen ?? "";
            address.placeholder = "";
          }
        };
        target.addEventListener("change", sync);
        row.sync = sync;
        // The server shows a target's address already: that isn't something typed.
        address.disabled = target.value !== "";
        sync();
      }
      row.querySelector('input[name$=".Label"]')?.addEventListener("input", () => this.preview());
      // A row filled in or emptied gets or loses its buttons (U-57).
      row.addEventListener("input", () => this.renumber());
      row.addEventListener("change", () => this.renumber());
      this.draggable(row);
    }
    this.list.addEventListener("dragover", (event) => this.dragOver(event));
    this.list.addEventListener("drop", (event) => event.preventDefault());
    this.renumber();
  }

  // The row's number is the grip: the row can be dragged only while it's held, so the fields in
  // it keep working as usual.
  draggable(row) {
    const grip = row.querySelector(".num");
    if (!grip) {
      return;
    }
    grip.classList.add("drag-handle");
    grip.title = this.dataset.drag ?? "";
    grip.addEventListener("pointerdown", () => {
      row.draggable = true;
    });
    grip.addEventListener("pointerup", () => {
      row.draggable = false;
    });
    row.addEventListener("dragstart", (event) => {
      if (!row.draggable) {
        event.preventDefault();
        return;
      }
      this.dragging = row;
      row.classList.add("dragging");
      event.dataTransfer.effectAllowed = "move";
      event.dataTransfer.setData("text/plain", "");
    });
    row.addEventListener("dragend", () => {
      row.draggable = false;
      row.classList.remove("dragging");
      this.dragging = null;
      this.renumber();
      this.preview();
      this.announce(row);
    });
  }

  // While dragging, the row moves to where the pointer is: above a row's middle goes before it.
  dragOver(event) {
    const row = this.dragging;
    if (!row) {
      return;
    }
    event.preventDefault();
    event.dataTransfer.dropEffect = "move";
    const over = event.target.closest?.(".menu-rows > li");
    if (!over || over === row) {
      return;
    }
    const box = over.getBoundingClientRect();
    if (event.clientY < box.top + box.height / 2) {
      over.before(row);
    } else {
      over.after(row);
    }
  }

  announce(row) {
    const label = row.querySelector("input")?.value || row.querySelector("legend")?.textContent || "";
    this.status.textContent = fill(this.dataset.position, label, String(this.rows.indexOf(row) + 1), String(this.rows.length));
  }

  // The preview shows the labels in their current order, as the header will.
  preview() {
    const list = this.querySelector(".menu-preview ul");
    if (!list) {
      return;
    }
    list.replaceChildren(
      ...previewLabels(this.rows.map((row) => row.querySelector('input[name$=".Label"]')?.value))
        .map((label) => {
          const li = document.createElement("li");
          li.textContent = label;
          return li;
        }),
    );
  }

  get rows() {
    return [...this.list.children];
  }

  // Whether a row has an item: a label, a target or an address typed. Empty rows are for new items.
  filled(row) {
    const address = row.querySelector('input[name$=".Href"]');
    return hasItem({ label: row.querySelector('input[name$=".Label"]')?.value, target: row.querySelector("select")?.value, address: address?.value, addressDisabled: address?.disabled });
  }

  // Remove empties the row (U-57), which saving drops; the focus stays in it, on its label, and
  // what happened is said.
  removeButton(row) {
    const button = document.createElement("button");
    button.type = "button";
    button.className = "menu-remove";
    button.dataset.remove = "";
    button.innerHTML = '<span aria-hidden="true">×</span><span class="visually-hidden"></span>';
    button.lastElementChild.textContent = this.dataset.remove ?? "";
    button.addEventListener("click", () => {
      const label = row.querySelector('input[name$=".Label"]');
      const name = label?.value.trim() || row.querySelector("legend")?.textContent || "";
      if (label) {
        label.value = "";
      }
      const target = row.querySelector("select");
      if (target) {
        target.value = "";
      }
      row.clearTyped?.();
      row.sync?.();
      const address = row.querySelector('input[name$=".Href"]');
      if (address) {
        address.value = "";
      }
      label?.focus();
      this.renumber();
      this.preview();
      this.status.textContent = fill(this.dataset.removed, name);
    });
    return button;
  }

  button(text, row, step) {
    const button = document.createElement("button");
    button.type = "button";
    // An arrow for the eye, the name for assistive technology.
    button.innerHTML = `<span aria-hidden="true">${step < 0 ? "↑" : "↓"}</span><span class="visually-hidden"></span>`;
    button.lastElementChild.textContent = text;
    button.dataset.step = String(step);
    button.addEventListener("click", () => this.move(row, step, button));
    return button;
  }

  // The next item up or down, past empty rows.
  neighbour(row, step) {
    const rows = this.rows;
    const at = nextItem(rows.map((each) => this.filled(each)), rows.indexOf(row), step);
    return at < 0 ? null : rows[at];
  }

  move(row, step, button) {
    const target = this.neighbour(row, step);
    if (!target) {
      return;
    }
    if (step < 0) {
      target.before(row);
    } else {
      target.after(row);
    }
    this.renumber();
    this.preview();
    // At the top or the bottom, the pressed button is disabled now and can't hold the focus: the
    // row's other move button takes it, rather than the page (F-0248).
    const other = row.querySelector(`.menu-move button[data-step="${-step}"]`);
    (button.disabled && other && !other.disabled ? other : button).focus();
    this.announce(row);
  }

  // Positions and the numbers shown follow the rows' order. Only rows with an item have buttons
  // (U-57); the first item can't move up, the last can't move down.
  renumber() {
    const rows = this.rows;
    rows.forEach((row, index) => {
      const position = row.querySelector(".menu-position input");
      if (position) {
        position.value = String(index + 1);
      }
      const number = row.querySelector(".num");
      if (number) {
        number.textContent = String(index + 1);
      }
      const filled = this.filled(row);
      // Remove is named after its item, as Media's "Archive <file>" (rather than a list of
      // "Remove"): by its label, or its place when it has none yet.
      const removeName = row.querySelector(".menu-remove .visually-hidden");
      if (removeName) {
        const label = row.querySelector('input[name$=".Label"]')?.value.trim();
        removeName.textContent = label ? fill(this.dataset.removeNamed, label) : fill(this.dataset.removeItem, String(index + 1));
      }
      const buttons = row.querySelector(".menu-move");
      // Hiding the focused button would drop the focus to the page: it stays until it's gone.
      if (buttons && !(buttons.contains(document.activeElement) && !filled)) {
        buttons.hidden = !filled;
      }
      for (const button of row.querySelectorAll(".menu-move button[data-step]")) {
        button.disabled = !filled || !this.neighbour(row, Number(button.dataset.step));
      }
    });
  }
}

customElements.define("ws-menu-editor", WsMenuEditor);
