// The proof of work's key derivation (ADR 0011, T-0188), shared by the worker and the fallback on
// the page: PBKDF2-SHA-256 of the number, as decimal text, with the challenge's salt and cost, as
// the server's ProofOfWork.HashOf derives it (tests/scripts/proof-vectors.json holds keys both check).

const encoder = new TextEncoder();

/**
 * Derives a number's 32-byte key.
 * @param {string} salt
 * @param {number} number
 * @param {number} cost PBKDF2's iterations
 * @returns {Promise<Uint8Array>}
 */
export async function derive(salt, number, cost) {
  const key = await crypto.subtle.importKey("raw", encoder.encode(String(number)), "PBKDF2", false, ["deriveBits"]);
  const bits = await crypto.subtle.deriveBits({ name: "PBKDF2", hash: "SHA-256", salt: encoder.encode(salt), iterations: cost }, key, 256);
  return new Uint8Array(bits);
}

/**
 * @param {string} hex lowercase hex
 * @returns {Uint8Array}
 */
export function fromHex(hex) {
  return new Uint8Array((hex.match(/../g) ?? []).map((pair) => parseInt(pair, 16)));
}

/**
 * @param {Uint8Array} a
 * @param {Uint8Array} b
 * @returns {boolean}
 */
export function equal(a, b) {
  if (a.length !== b.length) {
    return false;
  }

  for (let i = 0; i < a.length; i++) {
    if (a[i] !== b[i]) {
      return false;
    }
  }

  return true;
}

/**
 * Finds the number whose key is the challenge, or null when none up to maxNumber matches. One key
 * at a time: Chromium runs Web Crypto's PBKDF2 on a shared thread, so overlapping calls or more
 * workers don't go faster.
 * @param {string} algorithm
 * @param {string} salt
 * @param {string} challenge lowercase hex
 * @param {number} cost
 * @param {number} maxNumber
 * @returns {Promise<number | null>}
 */
export async function find(algorithm, salt, challenge, cost, maxNumber) {
  if (algorithm !== "PBKDF2/SHA-256") {
    return null;
  }

  const target = fromHex(challenge);
  for (let number = 0; number <= maxNumber; number++) {
    if (equal(await derive(salt, number, cost), target)) {
      return number;
    }
  }

  return null;
}
