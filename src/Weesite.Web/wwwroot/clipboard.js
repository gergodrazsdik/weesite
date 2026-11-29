// Copying (T-0224, F-0120): text, or HTML with a plain-text fallback, where the clipboard works.
// Without it, Copy buttons stay hidden and the text is there to select. An outcome goes to a
// status region, so screen readers hear it: a button's own text changing under an aria-label
// isn't announced (F-0117).

import { say } from "./status.js";

// Whether text can be copied here.
export const canCopy = () => Boolean(navigator.clipboard?.writeText);

// Whether HTML can be copied here, with its plain text.
export const canCopyRich = () => Boolean(navigator.clipboard?.write && window.ClipboardItem);

// Copies text; whether it was copied.
export const copyText = async (text) => {
  try {
    await navigator.clipboard.writeText(text ?? "");
    return true;
  } catch {
    return false;
  }
};

// Copies HTML with its plain text; whether it was copied.
export const copyRich = async (html, text) => {
  try {
    await navigator.clipboard.write([
      new ClipboardItem({
        "text/html": new Blob([html], { type: "text/html" }),
        "text/plain": new Blob([text], { type: "text/plain" }),
      }),
    ]);
    return true;
  } catch {
    return false;
  }
};

// The admin's Copy buttons: a button with data-copy="id" copies that field's text (its value, or
// its text). The outcome goes to the region statusFor gives, in its data-copied and
// data-copy-failed, written by the page from its resources (T-0222).
export const setUpCopy = (buttons, statusFor) => {
  if (!canCopy()) {
    return;
  }
  for (const button of buttons) {
    const field = document.getElementById(button.dataset.copy);
    if (!field) {
      continue;
    }
    button.hidden = false;
    button.addEventListener("click", async () => {
      const status = statusFor(button);
      const copied = await copyText(field.value ?? field.textContent ?? "");
      say(status, (copied ? status?.dataset.copied : status?.dataset.copyFailed) ?? "");
    });
  }
};
