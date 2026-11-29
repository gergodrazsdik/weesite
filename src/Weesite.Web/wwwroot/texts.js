// A script's texts come from the page, in its data attributes (T-0222); those with values in them
// have placeholders, {0}, {1}, which the script fills (T-0228).

// The text with each {N} replaced by the Nth value, taken as it is ($ included). A missing text is
// empty, and a missing value leaves nothing in its place.
export const fill = (template, ...values) => values.reduce((text, value, index) => text.replace(`{${index}}`, () => value ?? ""), template ?? "");
