// The modules the scripts share (T-0224): storage that may refuse, the status line and copying.
// The browser's objects are stood in for by small fakes on globalThis, which the modules read
// when they're called.
import assert from "node:assert/strict";
import { afterEach, beforeEach, describe, test } from "node:test";
import { canCopy, copyText } from "../../src/Weesite.Web/wwwroot/clipboard.js";
import { say } from "../../src/Weesite.Web/wwwroot/status.js";
import { changeObject, readJson, readObject, readText, remove, removeAll, writeJson, writeText } from "../../src/Weesite.Web/wwwroot/stored.js";

// A Storage with the methods the module uses.
const memoryStorage = () => {
  const items = new Map();
  return {
    get length() {
      return items.size;
    },
    key: (index) => [...items.keys()][index] ?? null,
    getItem: (key) => (items.has(key) ? items.get(key) : null),
    setItem: (key, value) => items.set(key, String(value)),
    removeItem: (key) => items.delete(key),
  };
};

// A Storage that refuses everything, as in a private window or with blocked site data.
const refusingStorage = () =>
  new Proxy(
    {},
    {
      get() {
        throw new Error("The operation is insecure.");
      },
    },
  );

const keep = (name) => Object.getOwnPropertyDescriptor(globalThis, name);
const put = (name, value) => Object.defineProperty(globalThis, name, { value, configurable: true, writable: true });
const restore = (name, saved) => (saved ? Object.defineProperty(globalThis, name, saved) : delete globalThis[name]);

describe("stored", () => {
  let savedLocal;
  let savedSession;
  beforeEach(() => {
    savedLocal = keep("localStorage");
    savedSession = keep("sessionStorage");
    put("localStorage", memoryStorage());
    put("sessionStorage", memoryStorage());
  });
  afterEach(() => {
    restore("localStorage", savedLocal);
    restore("sessionStorage", savedSession);
  });

  test("text round-trips, and session keeps its own", () => {
    assert.equal(writeText("k", "local"), true);
    assert.equal(writeText("k", "session", true), true);
    assert.equal(readText("k"), "local");
    assert.equal(readText("k", true), "session");
    remove("k");
    assert.equal(readText("k"), null);
    assert.equal(readText("k", true), "session");
  });

  test("JSON round-trips; what doesn't parse reads as null", () => {
    assert.equal(writeJson("j", { a: [1, 2] }), true);
    assert.deepEqual(readJson("j"), { a: [1, 2] });
    writeText("bad", "{not json");
    assert.equal(readJson("bad"), null);
    assert.equal(readJson("missing"), null);
  });

  test("an object is {} when it's missing, unreadable or not an object", () => {
    assert.deepEqual(readObject("missing"), {});
    writeText("text", '"just text"');
    assert.deepEqual(readObject("text"), {});
    writeText("bad", "{not json");
    assert.deepEqual(readObject("bad"), {});
  });

  test("changeObject changes what's kept and keeps it", () => {
    assert.equal(changeObject("o", (all) => (all.a = 1)), true);
    assert.equal(
      changeObject("o", (all) => {
        all.b = 2;
        delete all.a;
      }),
      true,
    );
    assert.deepEqual(readObject("o"), { b: 2 });
  });

  test("removeAll forgets the keys with the prefix only", () => {
    writeText("weesite:unsaved:a", "1");
    writeText("weesite:unsaved:b", "2");
    writeText("weesite:comments", "3");
    removeAll("weesite:unsaved:");
    assert.equal(readText("weesite:unsaved:a"), null);
    assert.equal(readText("weesite:unsaved:b"), null);
    assert.equal(readText("weesite:comments"), "3");
  });

  test("refused storage reads as nothing and says writes weren't kept, without throwing", () => {
    put("localStorage", refusingStorage());
    assert.equal(readText("k"), null);
    assert.equal(readJson("k"), null);
    assert.deepEqual(readObject("k"), {});
    assert.equal(writeText("k", "v"), false);
    assert.equal(writeJson("k", {}), false);
    assert.equal(changeObject("k", () => {}), false);
    assert.doesNotThrow(() => remove("k"));
    assert.doesNotThrow(() => removeAll("k"));
  });

  test("no storage at all reads as nothing too", () => {
    restore("localStorage", undefined);
    assert.equal(readText("k"), null);
    assert.equal(writeText("k", "v"), false);
  });
});

// An element with the class list and text the status line uses.
const region = (...classes) => {
  const list = new Set(classes);
  return {
    textContent: "",
    classList: {
      add: (...names) => names.forEach((name) => list.add(name)),
      remove: (...names) => names.forEach((name) => list.delete(name)),
    },
    get className() {
      return [...list].join(" ");
    },
  };
};

describe("say", () => {
  test("a tone gives the notice look while there's text, and the element keeps its own class", () => {
    const status = region("comment-status");
    say(status, "Sent.", "success");
    assert.equal(status.className, "comment-status notice success");
    assert.equal(status.textContent, "Sent.");
    say(status, "Couldn't send.", "error");
    assert.equal(status.className, "comment-status notice error");
  });

  test("without a tone or text it's plain", () => {
    const status = region("comment-status", "notice", "error");
    say(status, "Sending…");
    assert.equal(status.className, "comment-status");
    say(status, "", "error");
    assert.equal(status.className, "comment-status");
    assert.equal(status.textContent, "");
    say(status, undefined);
    assert.equal(status.textContent, "");
  });

  test("no element, nothing happens", () => {
    assert.doesNotThrow(() => say(null, "text", "error"));
  });
});

describe("clipboard", () => {
  let saved;
  beforeEach(() => {
    saved = Object.getOwnPropertyDescriptor(navigator, "clipboard");
  });
  afterEach(() => {
    if (saved) {
      Object.defineProperty(navigator, "clipboard", saved);
    } else {
      delete navigator.clipboard;
    }
  });
  const clipboard = (writeText) => Object.defineProperty(navigator, "clipboard", { value: writeText ? { writeText } : undefined, configurable: true });

  test("copies and says it did", async () => {
    const copied = [];
    clipboard(async (text) => copied.push(text));
    assert.equal(canCopy(), true);
    assert.equal(await copyText("hello"), true);
    assert.deepEqual(copied, ["hello"]);
  });

  test("a refused copy says it wasn't copied", async () => {
    clipboard(async () => {
      throw new Error("Write permission denied.");
    });
    assert.equal(await copyText("hello"), false);
  });

  test("without a clipboard there's nothing to copy with", () => {
    clipboard(undefined);
    assert.equal(canCopy(), false);
  });
});
