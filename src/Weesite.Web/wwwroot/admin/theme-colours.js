// The theme editor's colours as values (T-0228): reading a hex field, the colour in effect, what
// its picker shows, and the contrast check's ratio and texts, as the server computes and writes
// them (ThemePalette, Theme.razor). Pure functions, no DOM, so `node --test` checks them
// (tests/scripts/); <ws-theme-editor> reads its fields into them and renders what comes back.

const HEX = /^#([0-9a-f]{3}|[0-9a-f]{6})$/iu;

/**
 * A colour as #rrggbb in lower case, from #rgb or #rrggbb in any case, spaces around it allowed.
 * @param {string | undefined} value
 * @returns {string | null} null when it isn't one
 */
export const normalize = (value) => {
  const v = (value ?? "").trim().toLowerCase();
  if (!HEX.test(v)) {
    return null;
  }
  return v.length === 4 ? `#${v[1]}${v[1]}${v[2]}${v[2]}${v[3]}${v[3]}` : v;
};

/**
 * The colour in effect for a field: its own, or its default when it's empty or not a colour.
 * @param {string | undefined} value the field's value
 * @param {string | undefined} fallback its default
 * @returns {string} #rrggbb, black when neither is a colour
 */
export const colourOf = (value, fallback) => normalize(value) ?? normalize(fallback) ?? "#000000";

/**
 * What a field's colour picker shows: the field's colour, its default when the field is empty,
 * and while it holds something that isn't a colour (yet), the colour the picker showed before.
 * @param {string | undefined} value the field's value
 * @param {string | undefined} fallback its default
 * @param {string} [previous] what the picker showed; none at first
 * @returns {string} #rrggbb
 */
export const pickerColour = (value, fallback, previous) =>
  normalize(value) ?? ((value ?? "").trim() === "" || previous === undefined ? colourOf("", fallback) : previous);

// A colour's relative luminance (WCAG 2.2).
const luminance = (hex) => {
  const channel = (at) => {
    const c = parseInt(hex.slice(at, at + 2), 16) / 255;
    return c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * channel(1) + 0.7152 * channel(3) + 0.0722 * channel(5);
};

/**
 * The contrast ratio of two colours (WCAG 2.2), from 1 to 21, whichever is lighter.
 * @param {string} a #rrggbb
 * @param {string} b #rrggbb
 * @returns {number}
 */
export const contrast = (a, b) => {
  const [light, dark] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (light + 0.05) / (dark + 0.05);
};

/**
 * A ratio as the table shows it: "4.5 : 1".
 * @param {number} value
 * @returns {string}
 */
export const ratioText = (value) => `${value.toFixed(1)} : 1`;

/**
 * A minimum as the table shows it: 3, 4.5.
 * @param {number} minimum
 * @returns {string}
 */
export const minimumText = (minimum) => String(minimum % 1 === 0 ? minimum : minimum.toFixed(1));
