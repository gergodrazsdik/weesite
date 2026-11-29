// The theme editor's colours as values (admin/theme-colours.js): reading a hex field, the colour
// in effect, what its picker shows, and the contrast check's ratio and texts.
import assert from "node:assert/strict";
import { describe, test } from "node:test";
import { colourOf, contrast, minimumText, normalize, pickerColour, ratioText } from "../../src/Weesite.Web/wwwroot/admin/theme-colours.js";

describe("normalize", () => {
  test("gives #rrggbb in lower case, from the short form too", () => {
    assert.equal(normalize("#ABCDEF"), "#abcdef");
    assert.equal(normalize(" #a1B "), "#aa11bb");
  });

  test("gives null for anything else", () => {
    for (const value of ["", "abcdef", "#abcd", "#ggg", "red", undefined]) {
      assert.equal(normalize(value), null, String(value));
    }
  });
});

describe("colourOf", () => {
  test("is the field's colour, else its default, else black", () => {
    assert.equal(colourOf("#123", "#ffffff"), "#112233");
    assert.equal(colourOf("", "#FFFFFF"), "#ffffff");
    assert.equal(colourOf("#12", "#fff"), "#ffffff");
    assert.equal(colourOf("", ""), "#000000");
  });
});

describe("pickerColour", () => {
  test("shows the field's colour, or its default when it's empty", () => {
    assert.equal(pickerColour("#999", "#1a1a1a", "#000000"), "#999999");
    assert.equal(pickerColour("  ", "#1a1a1a", "#999999"), "#1a1a1a");
  });

  test("keeps what it showed while the field holds something that isn't a colour yet", () => {
    assert.equal(pickerColour("#99", "#1a1a1a", "#999999"), "#999999");
  });

  test("starts at the default when the field isn't a colour", () => {
    assert.equal(pickerColour("#99", "#1a1a1a"), "#1a1a1a");
  });
});

describe("contrast", () => {
  test("is 21 for black on white and 1 for a colour on itself, either way round", () => {
    assert.equal(contrast("#000000", "#ffffff"), 21);
    assert.equal(contrast("#ffffff", "#000000"), 21);
    assert.equal(contrast("#777777", "#777777"), 1);
  });

  test("matches WCAG's figures for greys on white", () => {
    assert.ok(Math.abs(contrast("#777777", "#ffffff") - 4.48) < 0.01);
    assert.ok(Math.abs(contrast("#999999", "#ffffff") - 2.85) < 0.01);
  });
});

describe("ratioText and minimumText", () => {
  test("write the ratio with one decimal and the minimum as the server does", () => {
    assert.equal(ratioText(contrast("#999999", "#ffffff")), "2.8 : 1");
    assert.equal(ratioText(21), "21.0 : 1");
    assert.equal(minimumText(3), "3");
    assert.equal(minimumText(4.5), "4.5");
  });
});
