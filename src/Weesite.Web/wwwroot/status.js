// A script's status line (T-0224): a role="status" (or alert) element whose text screen readers
// hear when it changes. With a tone, "success" or "error", it takes the site's notice look while
// it has text (.notice.success, .notice.error: U-03); empty, it's plain again. The element keeps
// its own classes.

export const say = (region, text, tone = "") => {
  if (!region) {
    return;
  }
  region.classList.remove("notice", "success", "error");
  if (text && tone) {
    region.classList.add("notice", tone);
  }
  region.textContent = text ?? "";
};
