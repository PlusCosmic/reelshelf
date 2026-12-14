import { describe, expect, it } from "vitest";
import type { GameCategoryResponse } from "@/api-client";
import type { TwitchClipSummary } from "@/shared/services/twitch";
import {
  buildTwitchImportRows,
  importableTwitchRows,
  setAllTwitchRowsSelected,
  setTwitchRowCategory,
  toggleTwitchRowSelection,
  twitchGamesToAdd,
} from "./twitchClipsImport";

const categories: GameCategoryResponse[] = [
  {
    id: "apex-id",
    name: "Apex Legends",
    slug: "apex-legends",
    coverUrl: null,
    keyArtUrl: null,
    gameLogoUrl: null,
    isCustom: false,
    clothColor: null,
  },
];

function makeClip(
  overrides: Partial<TwitchClipSummary> = {},
): TwitchClipSummary {
  return {
    id: "clip-1",
    title: "Big clutch",
    url: "https://clips.twitch.tv/clip-1",
    thumbnailUrl: null,
    durationSeconds: 30,
    viewCount: 12,
    createdAt: new Date(2026, 8, 5, 23, 30),
    creatorName: "harry",
    gameName: "Apex Legends",
    igdbId: 114795,
    suggestedCategoryId: "apex-id",
    alreadyImported: false,
    ...overrides,
  };
}

describe("twitch clip import rows", () => {
  it("pre-selects clips with a known game", () => {
    const rows = buildTwitchImportRows([makeClip()], [], categories);

    expect(rows).toHaveLength(1);
    expect(rows[0]).toMatchObject({
      categoryId: "apex-id",
      selected: true,
      status: "ready",
      title: "Big clutch",
    });
  });

  it("leaves clips without a known game unselected and offers to add the game", () => {
    const unknownGame = makeClip({
      id: "clip-2",
      suggestedCategoryId: null,
      gameName: "Valorant",
      igdbId: 126459,
    });
    const rows = buildTwitchImportRows([unknownGame], [], categories);

    expect(rows[0]).toMatchObject({
      categoryId: null,
      selected: false,
      status: "needs_game",
    });
    expect(twitchGamesToAdd(rows)).toEqual([
      { igdbId: 126459, name: "Valorant", count: 1 },
    ]);
    expect(importableTwitchRows(setAllTwitchRowsSelected(rows, true))).toEqual(
      [],
    );
  });

  it("marks clips the library already holds and keeps them out of the selection", () => {
    const rows = buildTwitchImportRows(
      [makeClip({ alreadyImported: true })],
      [],
      categories,
    );

    expect(rows[0]).toMatchObject({
      selected: false,
      status: "already_imported",
    });
    expect(toggleTwitchRowSelection(rows, "clip-1")[0].selected).toBe(false);
  });

  it("preserves review/in-flight state across refetches (including dropped rows and alreadyImported updates)", () => {
    const initial = buildTwitchImportRows(
      [
        makeClip({ id: "clip-1" }),
        makeClip({ id: "clip-done" }),
        makeClip({ id: "clip-dropped" }),
      ],
      [],
      categories,
    );
    const edited = setTwitchRowCategory(
      toggleTwitchRowSelection(initial, "clip-1"),
      "clip-1",
      null,
    ).map((row) => {
      if (row.clip.id === "clip-1")
        return { ...row, status: "importing" as const };
      if (row.clip.id === "clip-done")
        return { ...row, status: "saved" as const, importedClipId: "lib-1" };
      return row;
    });

    const merged = buildTwitchImportRows(
      [
        makeClip({ id: "clip-1", viewCount: 99, alreadyImported: true }),
        makeClip({ id: "clip-done", alreadyImported: true }),
        makeClip({ id: "clip-new" }),
      ],
      edited,
      categories,
    );

    expect(merged.map((row) => row.clip.id)).toEqual([
      "clip-1",
      "clip-done",
      "clip-new",
      "clip-dropped",
    ]);
    // Refetch reporting alreadyImported: true must not overwrite importing/saved rows.
    expect(merged[0]).toMatchObject({
      categoryId: null,
      selected: false,
      status: "importing",
    });
    expect(merged[0].clip.viewCount).toBe(99);
    expect(merged[1]).toMatchObject({
      status: "saved",
      importedClipId: "lib-1",
    });
  });
});
