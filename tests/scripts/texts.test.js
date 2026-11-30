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

test("a placeholder used twice takes its value both times", () => {
  assert.equal(fill("{0}, then {1}, then {0} again", "A", "B"), "A, then B, then A again");
});

test("a placeholder past the values stays", () => {
  assert.equal(fill("{0} and {1}", "Ada"), "Ada and {1}");
});

test("a placeholder inside a value stays as it is, as string.Format leaves it (F-0327)", () => {
  assert.equal(fill("{0} replied to {1}", "{1}", "Bob"), "{1} replied to Bob");
  assert.equal(fill("{0} and {1}", "{1}{0}", "$1"), "{1}{0} and $1");
});

test("placeholders past nine are filled by their number", () => {
  const values = Array.from({ length: 11 }, (_, index) => `v${index}`);
  assert.equal(fill("{1} {10} {11}", ...values), "v1 v10 {11}");
});

test("a missing text is empty and a missing value leaves nothing", () => {
  assert.equal(fill(undefined, "x"), "");
  assert.equal(fill("{0} languages", undefined), " languages");
  assert.equal(fill("No values"), "No values");
});
