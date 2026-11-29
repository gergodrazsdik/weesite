// What the scripts' dialogs share (T-0224).

// The admin's one way of asking before an action (U-02): an alert dialog labelled by its question
// and described by what happens, put at the end of the body and removed when it closes. The
// caller adds the parts (the text, the form, Cancel and the action), opens it and says where the
// focus goes. A described part keeps an id it has; one without gets `${id}-text-N`.
export const askDialog = ({ id, title, parts = [], described = [] }) => {
  const dialog = document.createElement("dialog");
  dialog.className = "code-dialog confirm-dialog";
  dialog.setAttribute("role", "alertdialog");
  const heading = document.createElement("h2");
  heading.id = `${id}-title`;
  heading.textContent = title ?? "";
  dialog.setAttribute("aria-labelledby", heading.id);
  described.forEach((part, index) => {
    part.id ||= `${id}-text-${index + 1}`;
  });
  if (described.length > 0) {
    dialog.setAttribute("aria-describedby", described.map((part) => part.id).join(" "));
  }
  dialog.append(heading, ...parts);
  dialog.addEventListener("close", () => dialog.remove());
  document.body.append(dialog);
  return dialog;
};

// A click on the dialog itself, not on what's in it, is on its backdrop: it closes. For dialogs
// whose content fills them (no padding of their own), such as the full-size image and Share.
export const closesOnBackdrop = (dialog) => {
  dialog.addEventListener("click", (event) => {
    if (event.target === dialog) {
      dialog.close();
    }
  });
};
