import type {
  Clip,
  ClipCategoryTotals,
  GameCategoryResponse,
} from "@/api-client";
import { libraryCopy } from "@/copy/library";
import {
  bookBinding,
  defaultCloth,
  formatDuration,
  hashBookId,
  spineTitle,
  type BookBinding,
} from "@/shared/utils/bookStyle";

export {
  bookBinding,
  defaultCloth,
  formatDuration,
  spineTitle,
  type BookBinding,
};

export interface GameShelfItem extends GameCategoryResponse {
  clipCount: number;
  unviewedCount: number;
  durationSeconds: number;
  sizeBytes: number;
}

const shortDateFormatter = new Intl.DateTimeFormat(undefined, {
  month: "short",
  day: "numeric",
  year: "numeric",
});

/**
 * Shelf tiles use the API's per-category totals rather than counting the clips in the payload,
 * which stops at a preview page per category and so undercounts a full shelf.
 */
export function makeGameShelf(
  categories: GameCategoryResponse[] = [],
  categoryTotals: ClipCategoryTotals[] = [],
): GameShelfItem[] {
  const totalsByCategory = new Map(
    categoryTotals.map((totals) => [totals.gameCategoryId, totals]),
  );

  return categories.map((category) => {
    const totals = totalsByCategory.get(category.id);
    return {
      ...category,
      clipCount: totals?.clipCount ?? 0,
      unviewedCount: totals?.unviewedCount ?? 0,
      durationSeconds: totals?.durationSeconds ?? 0,
      sizeBytes: totals?.storageBytes ?? 0,
    };
  });
}

const shortestBook = 236;
/** The tallest a spine stands, in desktop pixels. The bookcase is built to this, whichever books are on it. */
export const tallestBook = 300;

/** A spine's height in desktop pixels: the same seed always gives the same height. */
export function bookHeight(seed: number) {
  return shortestBook + (seed % (tallestBook - shortestBook + 1));
}

/** Spine size in desktop pixels: busier games are thicker, heights vary like a real shelf. */
export function bookSize(game: GameShelfItem) {
  const fullness = Math.sqrt(Math.min(game.clipCount, 300) / 300);
  return {
    width: Math.round(46 + 44 * fullness),
    height: bookHeight(hashBookId(game.id)),
  };
}

export function categoryTotalsFor(
  categoryTotals: ClipCategoryTotals[],
  categoryId: string,
) {
  const totals = categoryTotals.find(
    (item) => item.gameCategoryId === categoryId,
  );
  return {
    clipCount: totals?.clipCount ?? 0,
    unviewedCount: totals?.unviewedCount ?? 0,
    durationSeconds: totals?.durationSeconds ?? 0,
    storageBytes: totals?.storageBytes ?? 0,
  };
}

export function categoryForClip(
  clip: Clip,
  categories: GameCategoryResponse[],
) {
  return categories.find(
    (category) =>
      category.id === clip.gameCategoryId ||
      category.slug === clip.categorySlug,
  );
}

/** The clip's thumbnail, or null until it exists (an R2 clip's worker hasn't made it yet). */
export function thumbnailUrl(clip: Clip) {
  return clip.video.thumbnailUrl;
}

/** An Apex legend's portrait in `public/apex-legends/`, named after the legend ("Mad Maggie" is `mad-maggie.png`). */
export function legendPortraitUrl(legend: string) {
  const slug = legend
    .toLowerCase()
    .replace(/[^a-z]+/g, "-")
    .replace(/^-|-$/g, "");
  return `/apex-legends/${slug}.png`;
}

export function formatDate(date: Date | string | undefined) {
  if (!date) return libraryCopy.clip.unknownDate;
  return shortDateFormatter.format(new Date(date));
}
