// The Markdown editor's kept copy (admin/md-kept.js): written 800 ms after typing stops, or at once
// on leaving (F-0329), and dropped by the page a save leads to when it holds what was saved, unchanged
// saves included (F-0330), but not when it was written since (F-0110).
import assert from "node:assert/strict";
import { describe, mock, test } from "node:test";
import { debounce, dropAfterSave } from "../../src/Weesite.Web/wwwroot/admin/md-kept.js";

describe("debounce", () => {
  test("calls once calls stop, with the last arguments", (t) => {
    t.mock.timers.enable({ apis: ["setTimeout"] });
    const fn = mock.fn();
    const call = debounce(fn, 800);
    call(1);
    t.mock.timers.tick(500);
    call(2);
    t.mock.timers.tick(799);
    assert.equal(fn.mock.callCount(), 0);
    t.mock.timers.tick(1);
    assert.deepEqual(fn.mock.calls.map((c) => c.arguments), [[2]]);
  });

  test("flush makes a waiting call at once, and only once", (t) => {
    t.mock.timers.enable({ apis: ["setTimeout"] });
    const fn = mock.fn();
    const call = debounce(fn, 800);
    call("typed");
    call.flush();
    assert.deepEqual(fn.mock.calls.map((c) => c.arguments), [["typed"]]);
    t.mock.timers.tick(800);
    call.flush();
    assert.equal(fn.mock.callCount(), 1);
  });

  test("flush with nothing waiting does nothing", () => {
    const fn = mock.fn();
    debounce(fn, 800).flush();
    assert.equal(fn.mock.callCount(), 0);
  });

  test("cancel drops a waiting call", (t) => {
    t.mock.timers.enable({ apis: ["setTimeout"] });
    const fn = mock.fn();
    const call = debounce(fn, 800);
    call();
    call.cancel();
    t.mock.timers.tick(800);
    call.flush();
    assert.equal(fn.mock.callCount(), 0);
  });
});

describe("dropAfterSave", () => {
  test("a copy at another version is what was saved", () => {
    assert.equal(dropAfterSave({ etag: "v1" }, "v2"), true);
  });

  test("a copy the save sent goes, even when the save changed nothing and the version stayed", () => {
    assert.equal(dropAfterSave({ etag: "v1", submitted: true }, "v1"), true);
  });

  test("a copy written since, at the saved version, stays", () => {
    assert.equal(dropAfterSave({ etag: "v2" }, "v2"), false);
  });

  test("no copy, nothing to drop", () => {
    assert.equal(dropAfterSave(null, "v1"), false);
    assert.equal(dropAfterSave(undefined, "v1"), false);
  });
});
