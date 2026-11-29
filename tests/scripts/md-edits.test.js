// The Markdown editor's toolbar edits and word count (admin/md-edits.js), as <ws-md-editor>
// applies them to its textarea.
import assert from "node:assert/strict";
import { describe, test } from "node:test";
import { countWords, markdownEdit } from "../../src/Weesite.Web/wwwroot/admin/md-edits.js";

// The toolbar's actions, as ws-md-editor.js's ACTIONS has them (the parts the edits read).
const BOLD = { before: "**", after: "**", placeholder: "bold text" };
const ITALIC = { before: "_", after: "_", placeholder: "italic text" };
const CODE = { before: "`", after: "`", placeholder: "code" };
const LINK = { before: "[", after: "](https://)", placeholder: "link text", selectAfter: "https://" };
const HEADING = { line: "## ", placeholder: "Heading" };
const LIST = { line: "- ", placeholder: "item" };
const NUMBERED = { numbered: true, placeholder: "item" };
const RULE = { block: "---" };

// Applies an action as the textarea does: value with the selection from start to end (end = start
// by default), giving the new value and what's selected after.
const apply = (action, value, start, end = start) => {
  const edit = markdownEdit(action, value, start, end);
  const text = value.slice(0, edit.start) + edit.text + value.slice(edit.end);
  return { value: text, selected: text.slice(edit.from, edit.to), from: edit.from, to: edit.to };
};

// The selection of a word in a text.
const around = (value, word) => [value.indexOf(word), value.indexOf(word) + word.length];

describe("marks around the selection", () => {
  test("wrap the selected text and keep it selected", () => {
    assert.deepEqual(apply(BOLD, "a word b", ...around("a word b", "word")), { value: "a **word** b", selected: "word", from: 4, to: 8 });
    assert.equal(apply(ITALIC, "a word b", ...around("a word b", "word")).value, "a _word_ b");
    assert.equal(apply(CODE, "a word b", ...around("a word b", "word")).value, "a `word` b");
  });

  test("wrap a selected placeholder when nothing is selected", () => {
    assert.deepEqual(apply(BOLD, "ab", 1), { value: "a**bold text**b", selected: "bold text", from: 3, to: 12 });
  });

  test("come off when pressed again, marks outside the selection or inside it", () => {
    assert.deepEqual(apply(BOLD, "a **word** b", ...around("a **word** b", "word")), { value: "a word b", selected: "word", from: 2, to: 6 });
    assert.deepEqual(apply(BOLD, "a **word** b", ...around("a **word** b", "**word**")), { value: "a word b", selected: "word", from: 2, to: 6 });
    assert.equal(apply(CODE, "`x`", 1, 2).value, "x");
  });

  test("italic's _ isn't taken from a run of them", () => {
    assert.equal(apply(ITALIC, "a __x__ b", ...around("a __x__ b", "x")).value, "a ___x___ b");
  });

  test("a link around chosen text selects the address to type", () => {
    const done = apply(LINK, "see docs here", ...around("see docs here", "docs"));
    assert.equal(done.value, "see [docs](https://) here");
    assert.equal(done.selected, "https://");
  });

  test("a link without a selection selects its text", () => {
    assert.deepEqual(apply(LINK, "", 0), { value: "[link text](https://)", selected: "link text", from: 1, to: 10 });
  });

  test("a link is never taken off", () => {
    assert.equal(apply(LINK, "[x](https://)", 1, 2).value, "[[x](https://)](https://)");
  });
});

describe("line prefixes", () => {
  test("prefix each selected line", () => {
    assert.deepEqual(apply(LIST, "one\ntwo", 0, 7), { value: "- one\n- two", selected: "one\n- two", from: 2, to: 11 });
  });

  test("start at the beginning of the line the selection starts in", () => {
    assert.equal(apply(HEADING, "intro\nTitle here", 9).value, "intro\n## Title here");
  });

  test("put a placeholder on an empty line", () => {
    assert.deepEqual(apply(LIST, "", 0), { value: "- item", selected: "item", from: 2, to: 6 });
    assert.equal(apply(HEADING, "a\n", 2).value, "a\n## Heading");
  });

  test("number a numbered list's lines", () => {
    assert.deepEqual(apply(NUMBERED, "a\nb\nc", 0, 5), { value: "1. a\n2. b\n3. c", selected: "a\n2. b\n3. c", from: 3, to: 14 });
  });
});

describe("blocks", () => {
  test("go on lines of their own, with a blank line around them where there's text", () => {
    assert.equal(apply(RULE, "", 0).value, "---");
    assert.equal(apply(RULE, "text", 4).value, "text\n\n---");
    assert.equal(apply(RULE, "ab", 1).value, "a\n\n---\n\nb");
    assert.equal(apply(RULE, "a\n\nb", 2).value, "a\n\n---\n\nb");
    assert.equal(apply(RULE, "a\nb", 2).value, "a\n\n---\n\nb");
  });

  test("leave the caret after the block", () => {
    const done = apply(RULE, "ab", 1);
    assert.equal(done.value.slice(0, done.from), "a\n\n---");
    assert.equal(done.from, done.to);
  });

  test("select what the action names, such as a table's first heading", () => {
    const done = apply({ block: "| Column 1 | Column 2 |\n| --- | --- |", select: "Column 1" }, "x", 1);
    assert.equal(done.value, "x\n\n| Column 1 | Column 2 |\n| --- | --- |");
    assert.equal(done.selected, "Column 1");
  });

  test("a function block wraps the selection, as code goes into a fence", () => {
    const fence = { block: (selected) => `\`\`\`js\n${selected || "code"}\n\`\`\`` };
    assert.equal(apply(fence, "let x;", 0, 6).value, "```js\nlet x;\n```");
    assert.equal(apply(fence, "", 0).value, "```js\ncode\n```");
  });
});

describe("countWords", () => {
  test("counts the words of the text, not its marks", () => {
    assert.equal(countWords(""), 0);
    assert.equal(countWords("# A heading\n\n> A **bold** _quote_ with `code` here."), 8);
    assert.equal(countWords("- one\n- two\n1. three\n2) four"), 4);
  });

  test("leaves link and image addresses and image placements out", () => {
    assert.equal(countWords("See [the docs](https://example.org/a/b) and ![a cat](/media/cat.jpg){width=50}."), 6);
  });

  test("leaves HTML tags, table pipes and rows and code fences out", () => {
    assert.equal(countWords("<p>Hello <em>there</em></p>"), 2);
    assert.equal(countWords("| a | b |\n| --- | :---: |\n| c | d |"), 4);
    assert.equal(countWords("```js\nrun();\n```"), 1);
  });

  test("keeps snake_case words whole", () => {
    assert.equal(countWords("a snake_case name"), 3);
  });
});
