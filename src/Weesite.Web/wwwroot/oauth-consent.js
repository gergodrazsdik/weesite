// The OAuth consent page (ADR 0007): "Ask me in the app before anything is published" is an
// option of publishing (T-0198), so it can be changed only while publishing is chosen. Ticked by
// default, the safer choice. Without JavaScript it stays enabled, and the site ignores it for the
// other choices.
const choice = document.querySelector("fieldset.oauth-choice");
const ask = choice?.querySelector('input[name="ask_before_publishing"]');
if (choice instanceof HTMLFieldSetElement && ask instanceof HTMLInputElement) {
  const update = () => {
    const publishing = choice.querySelector('input[name="access"][value="publish"]');
    ask.disabled = !(publishing instanceof HTMLInputElement && publishing.checked);
  };
  choice.addEventListener("change", update);
  update();
}
