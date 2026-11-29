// The visitor proof's key derivation (visitor-proof-kdf.js) against the keys the server derives
// too (proof-vectors.json, checked on its side by ProofVectorTests.cs), so the two can't drift.
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { describe, test } from "node:test";
import { derive, equal, find, fromHex } from "../../src/Weesite.Web/wwwroot/visitor-proof-kdf.js";

const vectors = JSON.parse(await readFile(new URL("./proof-vectors.json", import.meta.url), "utf8"));
const hex = (bytes) => Buffer.from(bytes).toString("hex");

describe("derive", () => {
  for (const { salt, number, derived } of vectors.vectors) {
    test(`derives the server's key for ${number} with ${salt}`, async () => {
      const bytes = await derive(salt, number, vectors.iterations);
      assert.equal(bytes.length, 32);
      assert.equal(hex(bytes), derived);
    });
  }

  test("a different cost gives a different key", async () => {
    const [{ salt, number, derived }] = vectors.vectors;
    assert.notEqual(hex(await derive(salt, number, vectors.iterations - 1)), derived);
  });
});

describe("find", () => {
  const [{ salt, number, derived }] = vectors.vectors;

  test("finds the number whose key is the challenge", async () => {
    assert.equal(await find("PBKDF2/SHA-256", salt, derived, vectors.iterations, number + 5), number);
  });

  test("gives null when no number up to the maximum matches", async () => {
    assert.equal(await find("PBKDF2/SHA-256", salt, derived, vectors.iterations, number - 1), null);
  });

  test("gives null for another algorithm", async () => {
    assert.equal(await find("SHA-256", salt, derived, vectors.iterations, number + 5), null);
  });
});

describe("fromHex and equal", () => {
  test("reads lowercase hex", () => {
    assert.deepEqual([...fromHex("00ff10a0")], [0, 255, 16, 160]);
    assert.equal(fromHex("").length, 0);
  });

  test("compares bytes", () => {
    assert.equal(equal(fromHex("0102"), new Uint8Array([1, 2])), true);
    assert.equal(equal(fromHex("0102"), fromHex("0103")), false);
    assert.equal(equal(fromHex("0102"), fromHex("010203")), false);
  });
});
