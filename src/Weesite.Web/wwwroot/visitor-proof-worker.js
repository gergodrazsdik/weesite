// The proof of work's solver (ADR 0011), in a worker so typing never stutters: finds the number
// whose PBKDF2-SHA-256 key, with the challenge's salt and cost, is the challenge.
import { find } from "./visitor-proof-kdf.js";

self.addEventListener("message", async (event) => {
  const { algorithm, salt, challenge, cost, maxNumber } = event.data ?? {};
  try {
    self.postMessage({ number: await find(algorithm, salt, challenge, cost, maxNumber) });
  } catch {
    self.postMessage({ number: null });
  }
});
