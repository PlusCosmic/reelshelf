/**
 * Pure book-spine styling and clip duration formatting shared by the library bookcase and the Discord Activity.
 * Kept free of API-client types so strict sub-configs (`tsconfig.activity.json`) can import it directly.
 */

const defaultCloths = [
  "#6b4f3a",
  "#3f5a4a",
  "#4a4f6b",
  "#6b3f45",
  "#5c5a3a",
  "#3f5660",
  "#5e4a66",
  "#7a6a4f",
] as const;

export interface BookBinding {
  /** Cloth colour: the cover-derived one from the API, else a default cloth for the book. */
  cloth: string;
  /** Title ink that reads on the cloth. */
  ink: string;
  /** True for pale cloth, which takes dark ink and a fainter cover weave. */
  light: boolean;
}

const darkInk = "#13261c";
const lightInk = "#f4f7f4";

export function hashBookId(text: string) {
  let hash = 0;
  for (const char of text) hash = (hash * 31 + char.charCodeAt(0)) >>> 0;
  return hash;
}

/** The same book always gets the same default cloth. */
export function defaultCloth(id: string): string {
  return defaultCloths[hashBookId(id) % defaultCloths.length]!;
}

function relativeLuminance(hex: string) {
  const channel = (offset: number) => {
    const value = parseInt(hex.slice(offset, offset + 2), 16) / 255;
    return value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * channel(1) + 0.7152 * channel(3) + 0.0722 * channel(5);
}

function contrast(a: number, b: number) {
  return (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05);
}

/**
 * How a game's book is bound. Custom categories and games whose cover has not been read yet have
 * no cloth colour, and take a default cloth instead.
 */
export function bookBinding(game: {
  id: string;
  clothColor?: string | null | undefined;
}): BookBinding {
  const cloth =
    game.clothColor && /^#[0-9a-f]{6}$/i.test(game.clothColor)
      ? game.clothColor
      : defaultCloth(game.id);
  const luminance = relativeLuminance(cloth);
  const light =
    contrast(luminance, relativeLuminance(darkInk)) >
    contrast(luminance, relativeLuminance(lightInk));
  return { cloth, ink: light ? darkInk : lightInk, light };
}

/**
 * Splits a series prefix onto its own line of the spine, so "Call of Duty: Warzone" reads as a
 * small "Call of Duty" over a large "Warzone" instead of one long line that has to be cut.
 */
export function spineTitle(name: string): {
  series: string | null;
  title: string;
} {
  const split = name.indexOf(": ");
  if (split > 0 && name.length > 18) {
    return { series: name.slice(0, split), title: name.slice(split + 2) };
  }
  return { series: null, title: name };
}

export function formatDuration(seconds = 0) {
  const safeSeconds = Math.max(0, Math.floor(seconds));
  const h = Math.floor(safeSeconds / 3600);
  const m = Math.floor((safeSeconds % 3600) / 60);
  const s = safeSeconds % 60;
  if (h > 0)
    return `${h}:${String(m).padStart(2, "0")}:${String(s).padStart(2, "0")}`;
  return `${m}:${String(s).padStart(2, "0")}`;
}
