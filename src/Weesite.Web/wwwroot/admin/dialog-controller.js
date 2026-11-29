// The admin's modal dialogs in Lit (T-0228): a reactive controller that opens a <dialog> with
// showModal() and closes it, giving the focus back to the element that opened it (T-0224).
//
//   this.modal = new DialogController(this, () => this.querySelector(":scope > dialog.mine"));
//   render() { return html`… ${this.modal.used ? html`<dialog class="mine">…</dialog>` : nothing}`; }
//   await this.modal.open(button);   // then focus a field in it
//   this.modal.close();              // Cancel: the focus goes back to the button
//   this.modal.close(textarea);      // Insert: the focus goes to what the action changed
//
// The focus moves on close() itself, not on the dialog's close event, which comes later: by then
// an insert has put the focus in the text, and giving it back to the opener would take it away
// (F-0114). A dialog that closes by itself (Escape) gives it back on its close event.

const focusOn = (element) => {
  if (element?.isConnected) {
    element.focus();
  }
};

export class DialogController {
  /**
   * @param {HTMLElement} host The Lit element whose dialog it is.
   * @param {() => HTMLDialogElement | null | undefined} find The dialog, once it's on the page.
   */
  constructor(host, find) {
    this.host = host;
    this.find = find;
    // Whether the dialog has been asked for: a host renders it from its first opening on.
    this.used = false;
    this.opener = null;
    this.watched = new WeakSet();
    host.addController(this);
  }

  get dialog() {
    return this.find() ?? null;
  }

  /**
   * Opens the dialog as a modal: at once when it's on the page, the first time once the host has
   * rendered it.
   * @param {HTMLElement | null} opener Where the focus goes back to.
   * @returns {Promise<void>} Settled once the dialog is open.
   */
  open(opener) {
    this.opener = opener;
    if (!this.used) {
      this.used = true;
      this.host.requestUpdate();
    }
    if (this.dialog) {
      this.show();
      return Promise.resolve();
    }
    return this.host.updateComplete.then(() => this.show());
  }

  show() {
    const { dialog } = this;
    if (!dialog || dialog.open) {
      return;
    }
    if (!this.watched.has(dialog)) {
      this.watched.add(dialog);
      dialog.addEventListener("close", () => {
        if (this.closing) {
          this.closing = false;
        } else {
          focusOn(this.opener);
        }
      });
    }
    dialog.showModal();
  }

  /**
   * Closes the dialog and moves the focus now; its close event then leaves the focus there.
   * @param {HTMLElement | null} [focus] Where the focus goes: the opener, unless the action changed something else.
   */
  close(focus = this.opener) {
    const { dialog } = this;
    if (!dialog?.open) {
      return;
    }
    this.closing = true;
    dialog.close();
    focusOn(focus);
  }
}
