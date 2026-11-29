// The languages the Code block dialog (md-code-dialog.js) offers for a search, in order: a pure
// function, no DOM, so `node --test` checks it (tests/scripts/md-languages.test.js).

/**
 * The languages whose name or a fence name contains the query, ignoring case and the spaces around
 * it: a fence name the query is first, then a name that starts with it, then a fence name that
 * starts with it, then the rest; within each, the languages' own order. An empty query keeps them
 * all, in their order.
 * @param {{ name: string, fences: string[] }[]} languages The languages, fence names in lower case.
 * @param {string} query What was typed in the search field.
 * @returns {{ name: string, fences: string[] }[]} The matching languages.
 */
export const findLanguages = (languages, query) => {
  const q = query.trim().toLowerCase();
  const rank = (language) =>
    language.fences.includes(q) ? 0 : language.name.toLowerCase().startsWith(q) ? 1 : language.fences.some((f) => f.startsWith(q)) ? 2 : 3;
  return languages
    .filter((l) => q === "" || l.name.toLowerCase().includes(q) || l.fences.some((f) => f.includes(q)))
    .map((language, order) => ({ language, order }))
    .sort((a, b) => (q === "" ? a.order - b.order : rank(a.language) - rank(b.language) || a.order - b.order))
    .map((m) => m.language);
};
