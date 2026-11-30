// A script's texts come from the page, in its data attributes (T-0222); those with values in them
// have placeholders, {0}, {1}, which the script fills (T-0228).

// The text with every {N} replaced by the Nth value, in one pass, as .NET's string.Format fills a
// resource: a value is taken as it is, $ included, and a placeholder inside a value stays as it is
// (a commenter named {1}, F-0327). A missing text is empty, a missing value leaves nothing in its
// place, and a placeholder past the values stays as it is.
export const fill = (template, ...values) =>
  (template ?? "").replace(/\{(\d+)\}/g, (match, index) => (Number(index) < values.length ? String(values[index] ?? "") : match));
