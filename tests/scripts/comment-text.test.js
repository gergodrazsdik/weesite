// A comment's text without the page (comment-text.js): what comments.js and comment-parts.js
// build the comments from.
import assert from "node:assert/strict";
import { describe, test } from "node:test";
import { excerpt, fill, findLinks, quoteMax, relative, siteTime, textBlocks } from "../../src/Weesite.Web/wwwroot/comment-text.js";

describe("fill", () => {
  test("puts the values in their places", () => {
    assert.equal(fill("{0} replied to {1}", "Ada", "Bob"), "Ada replied to Bob");
  });

  test("leaves a missing value's place empty and a missing text empty", () => {
    assert.equal(fill("By {0}", null), "By ");
    assert.equal(fill(undefined, "Ada"), "");
    assert.equal(fill("{0} and {1}", "Ada"), "Ada and {1}");
  });
});

describe("quoteMax", () => {
  test("is a third of the box's limit", () => {
    assert.equal(quoteMax({ maxLength: 3000 }), 1000);
    assert.equal(quoteMax({ maxLength: 1001 }), 333);
  });

  test("takes 1000 for a box without a limit", () => {
    // A textarea without maxlength says -1.
    assert.equal(quoteMax({ maxLength: -1 }), 333);
    assert.equal(quoteMax({ maxLength: 0 }), 333);
  });
});

describe("excerpt", () => {
  test("leaves a short text as it is", () => {
    assert.equal(excerpt("Short.", 6), "Short.");
  });

  test("cuts between words, with … where it cut", () => {
    assert.equal(excerpt("one two three", 9), "one two …");
    assert.equal(excerpt("one two three", 8), "one two …");
  });

  test("drops an address that would be cut in two", () => {
    assert.equal(excerpt("see https://example.com/a/long/path", 20), "see …");
  });

  test("cuts a single long word where it must", () => {
    assert.equal(excerpt("abcdefghij", 5), "abcde …");
  });
});

describe("relative", () => {
  const now = Date.UTC(2026, 10, 29, 12, 0, 0);
  const ago = (seconds) => relative(new Date(now - seconds * 1000), "en", now);

  test("says how long ago in the largest whole step", () => {
    assert.equal(ago(10), "10 seconds ago");
    assert.equal(ago(5 * 60), "5 minutes ago");
    assert.equal(ago(3 * 3600), "3 hours ago");
    assert.equal(ago(2 * 86400), "2 days ago");
    assert.equal(ago(14 * 86400), "2 weeks ago");
    assert.equal(ago(90 * 86400), "3 months ago");
  });

  test("words the nearest ones", () => {
    assert.equal(ago(0), "now");
    assert.equal(ago(86400), "yesterday");
  });

  test("gives null from a year on", () => {
    assert.equal(ago(366 * 86400), null);
  });

  test("follows the language", () => {
    assert.equal(relative(new Date(now - 2 * 86400 * 1000), "de", now), "vorgestern");
  });

  test("gives null for a language Intl refuses", () => {
    assert.equal(relative(new Date(now - 60 * 1000), "not a language!", now), null);
  });
});

describe("findLinks", () => {
  const values = (text) => findLinks(text).map(({ value }) => value);

  test("finds http(s) and www. addresses, as the server does (VisitorText.Links)", () => {
    const text = "See https://a.example/1, https://b.example/2 and www.c.example/3.";
    assert.deepEqual(findLinks(text), [
      { index: 4, value: "https://a.example/1", href: "https://a.example/1" },
      { index: 25, value: "https://b.example/2", href: "https://b.example/2" },
      { index: 49, value: "www.c.example/3", href: "https://www.c.example/3" },
    ]);
  });

  test("leaves the punctuation after an address out", () => {
    assert.deepEqual(values("Go to https://example.org/page!?"), ["https://example.org/page"]);
    assert.deepEqual(values('"https://example.org/q"'), ["https://example.org/q"]);
  });

  test("keeps a closing bracket only with its opening one", () => {
    assert.deepEqual(values("(see https://x.example/a_(b))"), ["https://x.example/a_(b)"]);
    assert.deepEqual(values("[https://x.example/c]."), ["https://x.example/c"]);
  });

  test("skips what isn't an address", () => {
    assert.deepEqual(values("www. and http:// alone, or ftp://x.example"), []);
    assert.deepEqual(values("nohttps://x.example"), []);
  });
});

describe("textBlocks", () => {
  const blocks = (text) => textBlocks(text.split("\n"));

  test("reads paragraphs between empty lines, keeping single line breaks", () => {
    assert.deepEqual(blocks("One\ntwo\n\n\nThree"), [{ paragraph: "One\ntwo" }, { paragraph: "Three" }]);
  });

  test("reads lines starting with > or | as a quote, without their mark", () => {
    assert.deepEqual(blocks("Ada wrote:\n> Hello\n|  there\nThanks"), [
      { paragraph: "Ada wrote:" },
      { quote: [{ paragraph: "Hello\nthere" }] },
      { paragraph: "Thanks" },
    ]);
  });

  test("nests a quote of a quote", () => {
    assert.deepEqual(blocks("> > Inner\n> Outer"), [{ quote: [{ quote: [{ paragraph: "Inner" }] }, { paragraph: "Outer" }] }]);
  });

  test("nests four deep, then leaves the marks in the text", () => {
    assert.deepEqual(blocks(">>>>> Deep"), [{ quote: [{ quote: [{ quote: [{ quote: [{ paragraph: "> Deep" }] }] }] }] }]);
  });

  test("leaves out empty quotes and empty texts", () => {
    assert.deepEqual(blocks(">\n> \n\nText"), [{ paragraph: "Text" }]);
    assert.deepEqual(blocks(""), []);
  });
});

describe("siteTime", () => {
  const at = new Date("2026-11-30T16:05:09Z");

  test("writes the site's zone's time as the server does (SiteTime.Format)", () => {
    assert.equal(siteTime(at, "Europe/Budapest", false, false), "2026-11-30 17:05");
    assert.equal(siteTime(new Date("2026-01-02T03:04:00Z"), "America/New_York", false, false), "2026-01-01 22:04");
  });

  test("a 12-hour clock has no leading zero and says AM or PM", () => {
    assert.equal(siteTime(at, "Europe/Budapest", true, false), "2026-11-30 5:05 PM");
    assert.equal(siteTime(new Date("2026-11-30T00:05:00Z"), "UTC", true, true), "2026-11-30 12:05 AM UTC");
  });

  test("says UTC when the site's zone is UTC", () => {
    assert.equal(siteTime(at, "Etc/UTC", false, true), "2026-11-30 16:05 UTC");
  });

  test("a zone the browser doesn't know shows UTC, and says so", () => {
    assert.equal(siteTime(at, "Nowhere/Atlantis", false, false), "2026-11-30 16:05 UTC");
  });
});
