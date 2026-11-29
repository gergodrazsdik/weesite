// The menu editor's rows as values (admin/menu-rows.js): which rows hold an item, so saving keeps
// them and they get Move up and Move down, where those go, and the labels the preview shows.
import assert from "node:assert/strict";
import { describe, test } from "node:test";
import { hasItem, nextItem, previewLabels } from "../../src/Weesite.Web/wwwroot/admin/menu-rows.js";

describe("hasItem", () => {
  test("a label, a target or a typed address makes an item", () => {
    assert.equal(hasItem({ label: "Blog" }), true);
    assert.equal(hasItem({ target: "blog" }), true);
    assert.equal(hasItem({ address: "/tags" }), true);
  });

  test("an empty row isn't one, spaces and missing fields included", () => {
    assert.equal(hasItem({}), false);
    assert.equal(hasItem({ label: "  ", target: "", address: " " }), false);
  });

  test("the address a target shows, in its disabled field, isn't typed", () => {
    assert.equal(hasItem({ address: "/contact", addressDisabled: true }), false);
    assert.equal(hasItem({ target: "contact", address: "/contact", addressDisabled: true }), true);
  });
});

describe("nextItem", () => {
  const items = [true, false, true, false, false, true];

  test("goes up or down to the next item, past empty rows", () => {
    assert.equal(nextItem(items, 2, -1), 0);
    assert.equal(nextItem(items, 2, 1), 5);
    assert.equal(nextItem(items, 5, -1), 2);
  });

  test("gives -1 past the first and the last item", () => {
    assert.equal(nextItem(items, 0, -1), -1);
    assert.equal(nextItem(items, 5, 1), -1);
    assert.equal(nextItem([true, false, false], 0, 1), -1);
  });
});

describe("previewLabels", () => {
  test("lists the labels in order, trimmed, without the empty ones", () => {
    assert.deepEqual(previewLabels([" Blog ", "", undefined, "About", "  "]), ["Blog", "About"]);
  });
});
