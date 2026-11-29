// The Code block dialog's search (admin/md-languages.js): which languages match what was typed,
// and in what order.
import assert from "node:assert/strict";
import { describe, test } from "node:test";
import { findLanguages } from "../../src/Weesite.Web/wwwroot/admin/md-languages.js";

const languages = [
  { name: "Plain text", fences: ["text"] },
  { name: "C#", fences: ["cs", "csharp"] },
  { name: "Cython", fences: ["cython", "pyx"] },
  { name: "Happy", fences: ["happy"] },
  { name: "JavaScript", fences: ["js", "javascript", "mjs"] },
  { name: "Java", fences: ["java"] },
  { name: "Python", fences: ["python", "py"] },
  { name: "Scala", fences: ["scala"] },
];

const names = (query) => findLanguages(languages, query).map((language) => language.name);

describe("findLanguages", () => {
  test("a language the query names exactly comes first", () => {
    assert.deepEqual(names("java"), ["Java", "JavaScript"]);
    assert.deepEqual(names("py"), ["Python", "Cython", "Happy"]);
  });

  test("a name that starts with the query comes before one that only contains it", () => {
    assert.deepEqual(names("sc"), ["Scala", "JavaScript"]);
  });

  test("a fence name that starts with the query comes after a name that does and before one that only contains it", () => {
    assert.deepEqual(names("p"), ["Plain text", "Python", "Cython", "C#", "Happy", "JavaScript"]);
  });

  test("a fence name finds its language, though the name doesn't have it", () => {
    assert.deepEqual(names("csharp"), ["C#"]);
    assert.deepEqual(names("mjs"), ["JavaScript"]);
    assert.deepEqual(names("text"), ["Plain text"]);
  });

  test("case and the spaces around the query don't matter", () => {
    assert.deepEqual(names("PYTHON"), ["Python"]);
    assert.deepEqual(names("  Scala "), ["Scala"]);
    assert.deepEqual(names("c#"), ["C#"]);
  });

  test("an empty query keeps every language, in its order", () => {
    const all = languages.map((language) => language.name);
    assert.deepEqual(names(""), all);
    assert.deepEqual(names("   "), all);
  });

  test("a query nothing has finds nothing", () => {
    assert.deepEqual(names("cobol"), []);
  });

  test("the languages given are left as they are", () => {
    const before = structuredClone(languages);
    findLanguages(languages, "a");
    assert.deepEqual(languages, before);
  });
});
