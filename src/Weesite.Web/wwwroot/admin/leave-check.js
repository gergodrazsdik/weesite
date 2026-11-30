// Leaving a form with unsaved changes asks first (T-0109, F-0335): the browser's own "Leave site?"
// question, the only kind a page can raise when it's closed or left. Changes are the form's fields
// against what they held once the page had loaded, so a change undone (an item moved down and back
// up) isn't one; a page the server rendered with unsaved values (a save that failed) counts as
// changed from the start. Submitting the form doesn't ask; back from the browser's cache (after a
// submit or a cancelled leave), it asks again from there on.
//
// The menu page uses it; the editor (editor-form.js) and the media page (media-page.js) have the
// same check of their own.

/**
 * The form's fields as one string, to compare: what it would post, without the antiforgery token.
 * @param {HTMLFormElement} form
 * @returns {string}
 */
export const formFields = (form) => {
  const data = new FormData(form);
  data.delete("__RequestVerificationToken");
  return new URLSearchParams(data).toString();
};

/**
 * Asks before the page is left while the form has unsaved changes. Call it once the form holds
 * what the page loaded with: its fields are read then, or at the page's load if that's later.
 * @param {HTMLFormElement} form
 * @param {{ unsaved?: boolean }} [options] unsaved: the server rendered changes not saved yet.
 */
export function askBeforeLeaving(form, { unsaved = false } = {}) {
  /** @type {string | null} */
  let saved = null;
  const take = () => {
    saved = formFields(form);
  };
  if (document.readyState === "complete") {
    take();
  } else {
    window.addEventListener("load", take, { once: true });
  }
  let submitting = false;
  // Only the form's own submit, not a dialog's form inside it (F-0114).
  form.addEventListener("submit", (event) => {
    if (event.target === form) {
      submitting = true;
    }
  });
  window.addEventListener("pageshow", () => {
    submitting = false;
  });
  window.addEventListener("beforeunload", (event) => {
    if (submitting || saved === null) {
      return;
    }
    if (unsaved || formFields(form) !== saved) {
      event.preventDefault();
      event.returnValue = "";
    }
  });
}
