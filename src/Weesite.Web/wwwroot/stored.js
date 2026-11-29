// Browser storage for the scripts (T-0224): localStorage, or sessionStorage with `session`. It can
// be missing or refuse (private windows, blocked site data, a full quota), and it's only ever a
// convenience: reads then fall back, and writes say whether they were kept.

const area = (session) => (session ? sessionStorage : localStorage);

// The text kept under a key; null when there's none or storage can't be read.
export const readText = (key, session = false) => {
  try {
    return area(session).getItem(key);
  } catch {
    return null;
  }
};

// Keeps a text under a key; whether it was kept.
export const writeText = (key, value, session = false) => {
  try {
    area(session).setItem(key, value);
    return true;
  } catch {
    return false;
  }
};

// Forgets a key.
export const remove = (key, session = false) => {
  try {
    area(session).removeItem(key);
  } catch {
    // Nothing kept to forget.
  }
};

// Forgets every key that starts with a prefix.
export const removeAll = (prefix, session = false) => {
  try {
    const store = area(session);
    const keys = [];
    for (let i = 0; i < store.length; i++) {
      const key = store.key(i);
      if (key?.startsWith(prefix)) {
        keys.push(key);
      }
    }
    for (const key of keys) {
      store.removeItem(key);
    }
  } catch {
    // Nothing kept to forget.
  }
};

// The JSON kept under a key; null when there's none or it doesn't parse.
export const readJson = (key, session = false) => {
  try {
    return JSON.parse(readText(key, session) ?? "null");
  } catch {
    return null;
  }
};

// Keeps a value as JSON under a key; whether it was kept.
export const writeJson = (key, value, session = false) => writeText(key, JSON.stringify(value), session);

// An object kept under a key, {} when there's none, it doesn't parse or it isn't an object.
export const readObject = (key, session = false) => {
  const value = readJson(key, session);
  return value && typeof value === "object" ? value : {};
};

// Changes the object kept under a key and keeps it again; whether it was kept.
export const changeObject = (key, change, session = false) => {
  const all = readObject(key, session);
  change(all);
  return writeJson(key, all, session);
};
