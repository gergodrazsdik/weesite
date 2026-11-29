// The analytics page's values (admin/analytics-state.js): the update line's time in the site's
// zone and clock, where the keys move in the report's tabs, and which tab shows.
import assert from "node:assert/strict";
import { describe, test } from "node:test";
import { shownTab, tabAfter, updateClock } from "../../src/Weesite.Web/wwwroot/admin/analytics-state.js";

const at = new Date(Date.UTC(2026, 10, 29, 18, 30, 5));

describe("updateClock", () => {
  test("a site on UTC says so", () => {
    assert.equal(updateClock("UTC", false)(at), "18:30:05 UTC");
    assert.equal(updateClock("", false)(at), "18:30:05 UTC");
    assert.equal(updateClock(undefined, false)(at), "18:30:05 UTC");
  });

  test("another zone shows its own time, without a name", () => {
    assert.equal(updateClock("Europe/Budapest", false)(at), "19:30:05");
  });

  test("the 12-hour clock has no leading zero and says AM or PM", () => {
    assert.match(updateClock("America/New_York", true)(at), /^1:30:05\sPM$/u);
    assert.match(updateClock("UTC", true)(at), /^6:30:05\sPM UTC$/u);
  });

  test("a zone the browser doesn't know shows UTC on the 24-hour clock, and says so", () => {
    assert.equal(updateClock("Nowhere/Atlantis", true)(at), "18:30:05 UTC");
  });
});

describe("tabAfter", () => {
  test("the arrows move to the next and previous tab, round at the ends", () => {
    assert.equal(tabAfter(0, "ArrowRight", 5), 1);
    assert.equal(tabAfter(4, "ArrowRight", 5), 0);
    assert.equal(tabAfter(2, "ArrowLeft", 5), 1);
    assert.equal(tabAfter(0, "ArrowLeft", 5), 4);
  });

  test("Home and End go to the first and the last", () => {
    assert.equal(tabAfter(3, "Home", 5), 0);
    assert.equal(tabAfter(1, "End", 5), 4);
  });

  test("other keys don't move", () => {
    for (const key of ["Enter", " ", "ArrowDown", "Tab", "toString", "constructor"]) {
      assert.equal(tabAfter(1, key, 5), null, key);
    }
    assert.equal(tabAfter(0, "ArrowRight", 0), null);
  });
});

describe("shownTab", () => {
  const ids = ["pages-heading-tab", "referrers-heading-tab", "clients-heading-tab"];

  test("the tab chosen before shows again", () => {
    assert.equal(shownTab(ids, "clients-heading-tab"), 2);
  });

  test("without one, or with one the report no longer has, the first shows", () => {
    assert.equal(shownTab(ids, null), 0);
    assert.equal(shownTab(ids, "reactions-heading-tab"), 0);
    assert.equal(shownTab(ids, ""), 0);
  });
});
