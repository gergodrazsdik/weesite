// Puts text into a textarea as typing would, so Ctrl+Z takes it back as one step (T-0239):
// setRangeText changes the value outside the browser's undo history. execCommand is deprecated but
// still the only way into that history for a textarea; where it does nothing, setRangeText, with
// the input event typing would have sent. The textarea must be focusable: not under a modal dialog.
export const typeInto = (textarea, text, start, end) => {
  textarea.focus();
  textarea.setSelectionRange(start, end);
  const typed = text === "" ? start === end || document.execCommand("delete") : document.execCommand("insertText", false, text);
  if (!typed) {
    textarea.setRangeText(text, start, end, "end");
    textarea.dispatchEvent(new Event("input", { bubbles: true }));
  }
};
