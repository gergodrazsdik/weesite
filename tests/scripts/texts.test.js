// Filling a script's texts (texts.js), as the admin's scripts read them from data attributes.
import assert from "node:assert/strict";
import { test } from "node:test";
import { fill } from "../../src/Weesite.Web/wwwroot/texts.js";

test("each placeholder takes its value", () => {
  assert.equal(fill("{0} (Ctrl+{1})", "Bold", "B"), "Bold (Ctrl+B)");
  assert.equal(fill("Column {0}", "3"), "Column 3");
});

test("a value is taken as it is, dollar signs included", () => {
  assert.equal(fill("Kept at {0}.", "$& $1"), "Kept at $& $1.");
});

test("a missing text is empty and a missing value leaves nothing", () => {
  assert.equal(fill(undefined, "x"), "");
  assert.equal(fill("{0} languages", undefined), " languages");
  assert.equal(fill("No values"), "No values");
});
