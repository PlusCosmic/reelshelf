import { describe, expect, it } from "vitest";
import type { LandingShelfGame } from "@/api-client";
import { nextBookId, shelfFromPopularGames } from "./landingShelf";
import { bookSize } from "./reelshelf-model";

const game = (igdbId: number, name: string): LandingShelfGame => ({
  igdbId,
  name,
  slug: name.toLowerCase().replace(/[^a-z0-9]+/g, "-"),
  coverUrl: `https://images.igdb.com/igdb/image/upload/t_cover_big/co${igdbId}.jpg`,
  clothColor: igdbId % 2 ? "#b06c51" : null,
  keyArtUrl: `https://images.igdb.com/igdb/image/upload/t_1080p/ar${igdbId}.jpg`,
  screenshotUrls: [1, 2, 3].map(
    (shot) =>
      `https://images.igdb.com/igdb/image/upload/t_screenshot_med/sc${igdbId}-${shot}.jpg`,
  ),
});

const popular = Array.from({ length: 36 }, (_, index) =>
  game(index + 1, `Game ${index + 1}`),
);

/** A repeatable stand-in for Math.random. */
function seeded(seed: number) {
  let state = seed;
  return () => {
    state = (state * 1103515245 + 12345) % 2147483648;
    return state / 2147483648;
  };
}

describe("shelfFromPopularGames", () => {
  it("picks the requested number of unique games, varies across seeds, and handles empty input", () => {
    const first = shelfFromPopularGames(popular, 12, seeded(1));
    const second = shelfFromPopularGames(popular, 12, seeded(2));

    expect(first).toHaveLength(12);
    expect(new Set(first.map((book) => book.id)).size).toBe(12);
    expect(first.map((book) => book.id)).not.toEqual(
      second.map((book) => book.id),
    );
    expect(shelfFromPopularGames([], 12)).toEqual([]);
  });

  it("keeps cover/cloth/clip counts and deduplicates games listed twice regardless of case", () => {
    const [book] = shelfFromPopularGames([game(7, "Rust")], 12, seeded(3));
    expect(book).toMatchObject({
      id: "igdb-7",
      name: "Rust",
      coverUrl: "https://images.igdb.com/igdb/image/upload/t_cover_big/co7.jpg",
      clothColor: "#b06c51",
      isCustom: false,
    });
    expect(book.clipCount).toBeGreaterThanOrEqual(3);
    expect(book.unviewedCount).toBeLessThanOrEqual(book.clipCount);

    const deduped = shelfFromPopularGames(
      [game(1, "Rust"), game(2, "rust"), game(3, "Dota 2")],
      12,
      seeded(4),
    );
    expect(deduped.map((item) => item.name.toLowerCase()).sort()).toEqual([
      "dota 2",
      "rust",
    ]);
  });

  it("passes over books that would take the shelf past its width", () => {
    const shelf = shelfFromPopularGames(popular, 36, seeded(5), 400);
    const width = shelf.reduce(
      (total, book) => total + Math.round(bookSize(book).width * 0.85) + 3,
      0,
    );

    expect(shelf.length).toBeGreaterThan(0);
    expect(width).toBeLessThanOrEqual(400);
  });

  it("fits a dozen books in the desktop case nearly every visit", () => {
    const sizes = Array.from(
      { length: 200 },
      (_, seed) => shelfFromPopularGames(popular, 12, seeded(seed + 1)).length,
    );

    expect(sizes.filter((size) => size === 12).length).toBeGreaterThan(150);
    expect(Math.min(...sizes)).toBeGreaterThanOrEqual(10);
  });
});

describe("nextBookId", () => {
  it("cycles along the shelf, wraps around, and falls back to the first book or null", () => {
    const ids = ["a", "b", "c"];
    expect(nextBookId(ids, "a")).toBe("b");
    expect(nextBookId(ids, "c")).toBe("a");
    expect(nextBookId(ids, null)).toBe("a");
    expect(nextBookId(ids, "gone")).toBe("a");
    expect(nextBookId([], null)).toBeNull();
  });
});
