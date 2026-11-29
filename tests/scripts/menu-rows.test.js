// The menu editor's rows as values (admin/menu-rows.js): which rows hold an item, so saving keeps
// them and they get Move up and Move down, where those go, how rows move by button and drag, the
// labels the preview shows and what an address field shows for its target.
import assert from "node:assert/strict";
import { describe, test } from "node:test";
import { addressField, dropIndex, hasItem, moved, nextItem, previewLabels } from "../../src/Weesite.Web/wwwroot/admin/menu-rows.js";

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

describe("moved", () => {
  const rows = ["a", "b", "c", "d"];

  test("Move up puts the row before the item it passes, Move down after it", () => {
    assert.deepEqual(moved(rows, 2, 0), ["c", "a", "b", "d"]);
    assert.deepEqual(moved(rows, 0, 2), ["b", "c", "a", "d"]);
    assert.deepEqual(moved(rows, 3, 2), ["a", "b", "d", "c"]);
  });

  test("leaves the rows it's given as they were", () => {
    moved(rows, 0, 3);
    assert.deepEqual(rows, ["a", "b", "c", "d"]);
  });

  test("with the next item's index from nextItem, passes the empty rows between", () => {
    const items = [true, false, false, true];
    assert.deepEqual(moved(rows, 0, nextItem(items, 0, 1)), ["b", "c", "d", "a"]);
    assert.deepEqual(moved(rows, 3, nextItem(items, 3, -1)), ["d", "a", "b", "c"]);
  });
});

describe("dropIndex", () => {
  const rows = ["a", "b", "c", "d"];
  const drop = (from, over, before) => moved(rows, from, dropIndex(from, over, before));

  test("goes before the row it's over above its middle, after it below", () => {
    assert.deepEqual(drop(0, 2, true), ["b", "a", "c", "d"]);
    assert.deepEqual(drop(0, 2, false), ["b", "c", "a", "d"]);
    assert.deepEqual(drop(3, 1, true), ["a", "d", "b", "c"]);
    assert.deepEqual(drop(3, 1, false), ["a", "b", "d", "c"]);
  });

  test("stays put next to the row it's over on its own side", () => {
    assert.equal(dropIndex(1, 2, true), 1);
    assert.equal(dropIndex(2, 1, false), 2);
  });
});

describe("addressField", () => {
  test("a target disables the field, shows its address and keeps what was typed", () => {
    assert.deepEqual(addressField({ target: "contact", chosen: "/contact", address: "/notes", disabled: false, typed: "" }), {
      value: "/contact",
      disabled: true,
      placeholder: "",
      typed: "/notes",
    });
  });

  test("another target keeps what was typed before, not the address the last one showed", () => {
    assert.equal(addressField({ target: "blog", chosen: "blog", address: "/contact", disabled: true, typed: "/notes" }).typed, "/notes");
  });

  test("back to the address below, what was typed comes back with the placeholder", () => {
    assert.deepEqual(addressField({ target: "", address: "/contact", disabled: true, typed: "/notes" }), {
      value: "/notes",
      disabled: false,
      placeholder: "/tags",
      typed: "/notes",
    });
  });

  test("an address row keeps its value, and a target without an address shows none", () => {
    assert.equal(addressField({ target: "", address: "/tags", disabled: false, typed: "" }).value, "/tags");
    assert.equal(addressField({ target: "page:gone", address: "", disabled: false, typed: "" }).value, "");
  });
});
