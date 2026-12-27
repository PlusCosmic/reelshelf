import {
  ClipVideoStatus,
  type Clip,
  type LandingShelfGame,
} from "@/api-client";
import { landingCopy } from "@/copy/landing";
import { bookSize, type GameShelfItem } from "./reelshelf-model";

/** A book on the example shelf, with the pictures its example clips use. */
export type LandingBook = GameShelfItem & { screenshotUrls: string[] };

// Example clips run about this long, which a book's total length goes by.
const averageClipSeconds = 37;

const igdbCover = (id: string) =>
  `https://images.igdb.com/igdb/image/upload/t_cover_big/${id}.jpg`;

/**
 * Example games, bound in the cloth Reelshelf takes from each real cover. The classic page's polaroids use their
 * colours, and either page's shelf falls back to them when today's popular games can't be had.
 */
export const builtInShelf: LandingBook[] = (
  [
    ["Apex Legends", 142, 31, "#b06c51", "coa93z"],
    ["Marvel Rivals", 91, 4, "#928111", "cobxmn"],
    ["Balatro", 23, 0, "#326295", "co9f4g"],
    ["Slay the Spire II", 37, 2, "#2f2e57", "co82c5"],
    ["Minecraft", 58, 0, "#5a9148", "co8fu7"],
    ["ARC Raiders", 64, 0, "#382541", "co9rk1"],
  ] as const
).map(([name, clipCount, unviewedCount, clothColor, cover]) => {
  const slug = name.toLowerCase().replace(/[^a-z0-9]+/g, "-");
  return {
    id: slug,
    name,
    slug,
    coverUrl: igdbCover(cover),
    keyArtUrl: null,
    gameLogoUrl: null,
    isCustom: false,
    clothColor,
    clipCount,
    unviewedCount,
    durationSeconds: clipCount * averageClipSeconds,
    sizeBytes: 0,
    screenshotUrls: [],
  };
});

/** How many of the cached popular games one visit's example shelf shows. */
export const landingShelfSize = 12;

/**
 * The width the landing page's books may take, in desktop pixels at its 0.85 book scale: the case's 982 px row
 * less the pulled-out book (192 px), so a full shelf never needs scrolling on a desktop.
 */
export const landingShelfWidth = 982 - 192;
const landingBookScale = 0.85;
const bookGap = 3;

/** How long each book stays pulled out before the next one comes out. */
export const shelfCycleMs = 4500;

/**
 * One visit's example shelf: up to `count` of the popular games, picked and ordered at random, each with a made-up
 * clip count (so the spines vary in thickness the way a real library's do) and sometimes a few new clips. A book
 * that would take the shelf past `maxWidth` is passed over for a thinner one.
 */
export function shelfFromPopularGames(
  games: readonly LandingShelfGame[],
  count: number = landingShelfSize,
  random: () => number = Math.random,
  maxWidth: number = landingShelfWidth,
): LandingBook[] {
  const pool = [...games];
  for (let i = pool.length - 1; i > 0; i--) {
    const j = Math.floor(random() * (i + 1));
    [pool[i], pool[j]] = [pool[j], pool[i]];
  }

  const seen = new Set<string>();
  const shelf: LandingBook[] = [];
  let width = 0;
  for (const game of pool) {
    const name = game.name.trim();
    const key = name.toLowerCase();
    if (!name || seen.has(key)) continue;

    // Most libraries hold a few dozen clips of a game and a few hold hundreds.
    const clipCount = Math.round(3 + random() ** 1.8 * 277);
    const unviewedCount =
      random() < 0.3 ? 1 + Math.floor(random() * Math.min(24, clipCount)) : 0;
    const book: LandingBook = {
      id: `igdb-${game.igdbId}`,
      name,
      slug: game.slug,
      coverUrl: game.coverUrl,
      keyArtUrl: game.keyArtUrl,
      gameLogoUrl: null,
      isCustom: false,
      clothColor: game.clothColor,
      clipCount,
      unviewedCount,
      durationSeconds: clipCount * averageClipSeconds,
      sizeBytes: 0,
      screenshotUrls: game.screenshotUrls,
    };
    const bookWidth =
      Math.round(bookSize(book).width * landingBookScale) + bookGap;
    if (width + bookWidth > maxWidth) continue;
    seen.add(key);
    width += bookWidth;
    shelf.push(book);
    if (shelf.length === count) break;
  }
  return shelf;
}

/** The book that comes out after `current`, left to right and round again; the first when none is out. */
export function nextBookId(
  ids: readonly string[],
  current: string | null,
): string | null {
  if (ids.length === 0) return null;
  const index = current === null ? -1 : ids.indexOf(current);
  return ids[(index + 1) % ids.length];
}

const exampleSeconds = [24, 38, 66, 17, 52, 41];

/** The book an example shelf opens on: the one in the middle, where it is in view on a phone too. */
export function middleBook<Book>(shelf: readonly Book[]): Book | undefined {
  return shelf[Math.floor(shelf.length / 2)];
}

/** The shelf with a couple of new clips in the book it opens on, so a visitor sees what new ones look like. */
export function withNewClips(shelf: readonly LandingBook[]): LandingBook[] {
  const opening = middleBook(shelf);
  return shelf.map((book) =>
    book === opening ? { ...book, unviewedCount: 2 } : book,
  );
}

/** The `index`th example clip from the book at `place` on the shelf, recorded late in the evening `nightsAgo`. */
function exampleClip(
  shelf: readonly LandingBook[],
  place: number,
  index: number,
  nightsAgo: number,
  now: Date,
): Clip {
  const book = shelf[place];
  const { clips } = landingCopy.example;
  // Books take their titles in turn, so ones side by side never share any.
  const turn = place * 3 + index;
  const example = clips[turn % clips.length];
  const createdAt = new Date(now);
  createdAt.setDate(createdAt.getDate() - nightsAgo);
  createdAt.setHours(23, 10 - index * 23, 0, 0);
  const id = `${book.id}-${index}`;
  return {
    clipId: id,
    ownerId: "",
    videoId: id,
    gameCategoryId: book.id,
    categorySlug: book.slug,
    createdAt,
    video: {
      id,
      title: example.title,
      status: ClipVideoStatus.Ready,
      encodeProgress: 100,
      durationSeconds: exampleSeconds[turn % exampleSeconds.length],
      storageBytes: 0,
      uploadedAt: createdAt,
      thumbnailUrl: book.screenshotUrls[index] ?? null,
      sources: [],
    },
    tags: [...example.tags],
    isViewed: index >= book.unviewedCount,
    share: { shared: false },
    gameMetadata: null,
    legend: null,
  };
}

/** The example clips under the shelf: the pulled-out book's last night, or with none out, two nights across books. */
export function exampleClips(
  shelf: readonly LandingBook[],
  selectedId: string | null,
  now: Date,
): Clip[] {
  const selected = shelf.findIndex((book) => book.id === selectedId);
  if (selected >= 0)
    return [0, 1, 2].map((index) =>
      exampleClip(shelf, selected, index, 1, now),
    );
  const start = Math.max(0, Math.floor(shelf.length / 2) - 2);
  return shelf
    .slice(start, start + 4)
    .map((_, offset) =>
      exampleClip(shelf, start + offset, offset % 2, offset < 2 ? 1 : 3, now),
    );
}
