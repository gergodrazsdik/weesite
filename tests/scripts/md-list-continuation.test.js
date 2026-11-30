// Enter in a list or quote (admin/md-edits.js continueList, T-0239), as <ws-md-editor> applies it to
// its textarea.
import assert from "node:assert/strict";
import { describe, test } from "node:test";
import { continueList } from "../../src/Weesite.Web/wwwroot/admin/md-edits.js";

// Presses Enter in a text with the caret at "|" (or a selection between two "|"): the new text
// with the caret marked, or null when Enter is left to the browser.
const enter = (marked) => {
  const start = marked.indexOf("|");
  const second = marked.indexOf("|", start + 1);
  const end = second < 0 ? start : second - 1;
  const value = marked.replaceAll("|", "");
  const edit = continueList(value, start, end);
  if (edit === null) {
    return null;
  }
  assert.equal(edit.from, edit.to, "the caret, not a selection");
  const text = value.slice(0, edit.start) + edit.text + value.slice(edit.end);
  return `${text.slice(0, edit.from)}|${text.slice(edit.from)}`;
};

describe("Enter after a list item", () => {
  test("starts the next with the same bullet", () => {
    assert.equal(enter("- one|"), "- one\n- |");
    assert.equal(enter("* one|"), "* one\n* |");
    assert.equal(enter("+ one|"), "+ one\n+ |");
  });

  test("counts numbers up and keeps the delimiter", () => {
    assert.equal(enter("1. one|"), "1. one\n2. |");
    assert.equal(enter("1. one\n2. two\n3. three|"), "1. one\n2. two\n3. three\n4. |");
    assert.equal(enter("9) nine|"), "9) nine\n10) |");
  });

  test("continues a task as an open one", () => {
    assert.equal(enter("- [ ] milk|"), "- [ ] milk\n- [ ] |");
    assert.equal(enter("- [x] bread|"), "- [x] bread\n- [ ] |");
    assert.equal(enter("- [X] bread|"), "- [X] bread\n- [ ] |");
    assert.equal(enter("1. [x] first|"), "1. [x] first\n2. [ ] |");
  });

  test("continues a quote, and a list in a quote", () => {
    assert.equal(enter("> said|"), "> said\n> |");
    assert.equal(enter(">said|"), ">said\n>|");
    assert.equal(enter("> > deeper|"), "> > deeper\n> > |");
    assert.equal(enter("> - item|"), "> - item\n> - |");
  });

  test("keeps the indent and the marker's spacing", () => {
    assert.equal(enter("- one\n  - nested|"), "- one\n  - nested\n  - |");
    assert.equal(enter("\t* tabbed|"), "\t* tabbed\n\t* |");
    assert.equal(enter("1.  wide|"), "1.  wide\n2.  |");
  });

  test("with the caret in the middle, moves the rest to the new item", () => {
    assert.equal(enter("- one| two"), "- one\n- | two");
    assert.equal(enter("3. ab|cd\n4. ef"), "3. ab\n4. |cd\n4. ef");
    assert.equal(enter("- |one"), "- \n- |one");
  });

  test("replaces a selection within the line", () => {
    assert.equal(enter("- one |two| three"), "- one \n- | three");
  });

  test("leaves the lines around it as they were", () => {
    assert.equal(enter("Intro\n\n- one|\n\nAfter"), "Intro\n\n- one\n- |\n\nAfter");
  });
});

describe("Enter on an empty item", () => {
  test("takes the marker off and ends the list with a blank line", () => {
    assert.equal(enter("- one\n- two\n- |"), "- one\n- two\n\n|");
    assert.equal(enter("1. one\n2. |"), "1. one\n\n|");
    assert.equal(enter("- [ ] milk\n- [ ] |"), "- [ ] milk\n\n|");
    assert.equal(enter("- [ ] milk\n- [ ]|"), "- [ ] milk\n\n|");
    assert.equal(enter("- one\n  - |"), "- one\n\n|");
    assert.equal(enter("- one\n-   |"), "- one\n\n|");
  });

  test("ends a quote, or a list in a quote but not the quote", () => {
    assert.equal(enter("> said\n> |"), "> said\n\n|");
    assert.equal(enter("> - item\n> - |"), "> - item\n>\n> |");
  });

  test("keeps the text after it", () => {
    assert.equal(enter("- one\n- |\nNext"), "- one\n\n|\nNext");
  });
});

describe("Enter is left to the browser", () => {
  test("on a line that isn't an item", () => {
    assert.equal(enter("plain|"), null);
    assert.equal(enter("-not a list|"), null);
    assert.equal(enter("1.5 kilos|"), null);
    assert.equal(enter("**bold**|"), null);
    assert.equal(enter("|"), null);
    assert.equal(enter("- one\n\n|"), null);
  });

  test("on a rule", () => {
    assert.equal(enter("- - -|"), null);
    assert.equal(enter("* * *|"), null);
  });

  test("with the caret in or before the marker", () => {
    assert.equal(enter("|- one"), null);
    assert.equal(enter("-| one"), null);
    assert.equal(enter("12|. twelve"), null);
    assert.equal(enter("  |- nested"), null);
  });

  test("with a selection over lines", () => {
    assert.equal(enter("- o|ne\n- tw|o"), null);
  });

  test("inside a fenced code block", () => {
    assert.equal(enter("```\n- not an item|\n```"), null);
    assert.equal(enter("~~~sh\n> prompt|"), null);
    assert.equal(enter("````md\n```\n- still code|\n````"), null);
    assert.equal(enter("  ```js\n1. code|"), null);
  });

  test("but not after the code block closes", () => {
    assert.equal(enter("```\ncode\n```\n- item|"), "```\ncode\n```\n- item\n- |");
    assert.equal(enter("~~~\n```\n~~~\n- item|"), "~~~\n```\n~~~\n- item\n- |");
    // A fence of the other character doesn't close it.
    assert.equal(enter("```\n~~~\n- code|"), null);
  });
});

describe("Windows line endings in the value", () => {
  test("continue with a \\r\\n line", () => {
    assert.equal(enter("- one|\r\n- two"), "- one\r\n- |\r\n- two");
    assert.equal(enter("1. one\r\n2. two|\r\n"), "1. one\r\n2. two\r\n3. |\r\n");
  });

  test("end an empty item with a \\r\\n blank line", () => {
    assert.equal(enter("- one\r\n- |\r\nNext"), "- one\r\n\r\n|\r\nNext");
  });

  test("count fences on \\r\\n lines", () => {
    assert.equal(enter("```\r\n- code|\r\n```"), null);
    assert.equal(enter("```\r\ncode\r\n```\r\n- item|"), "```\r\ncode\r\n```\r\n- item\r\n- |");
  });
});
