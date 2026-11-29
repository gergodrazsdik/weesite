// A script's texts come from the page, in its data attributes (T-0222); those with values in them
// have placeholders, {0}, {1}, which the script fills (T-0228).

// The text with every {N} replaced by the Nth value, taken as it is ($ included), as .NET's
// string.Format fills a resource. A missing text is empty, a missing value leaves nothing in its
// place, and a placeholder past the values stays as it is.
export const fill = (template, ...values) => values.reduce((text, value, index) => text.replaceAll(`{${index}}`, () => value ?? ""), template ?? "");
