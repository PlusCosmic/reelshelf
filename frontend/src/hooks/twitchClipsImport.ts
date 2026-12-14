import type { GameCategoryResponse } from "@/api-client";
import type { TwitchClipSummary } from "@/shared/services/twitch";
import { twitchImportCopy } from "@/copy/twitchImport";

export type TwitchImportStatus =
  | "already_imported"
  | "needs_game"
  | "ready"
  | "importing"
  | "saved"
  | "duplicate"
  | "error";

export type TwitchImportRow = {
  clip: TwitchClipSummary;
  title: string;
  categoryId: string | null;
  selected: boolean;
  status: TwitchImportStatus;
  error: string | null;
  importedClipId: string | null;
};

/**
 * Turns the clips Twitch returned into review rows, keeping whatever the user already changed on rows
 * that were listed before (selection, game, title, import progress). Rows for clips that dropped out of
 * the listing are kept too, so an import in flight is never lost to a refetch.
 */
export function buildTwitchImportRows(
  clips: TwitchClipSummary[],
  existing: TwitchImportRow[],
  categories: GameCategoryResponse[],
): TwitchImportRow[] {
  const existingById = new Map(existing.map((row) => [row.clip.id, row]));
  const categoryIds = new Set(categories.map((category) => category.id));
  const seen = new Set<string>();
  const rows: TwitchImportRow[] = [];

  for (const clip of clips) {
    seen.add(clip.id);
    const previous = existingById.get(clip.id);
    if (previous) {
      rows.push({ ...previous, clip });
      continue;
    }

    const categoryId =
      clip.suggestedCategoryId && categoryIds.has(clip.suggestedCategoryId)
        ? clip.suggestedCategoryId
        : null;
    rows.push({
      clip,
      title: clip.title,
      categoryId,
      selected: !clip.alreadyImported && categoryId !== null,
      status: clip.alreadyImported
        ? "already_imported"
        : categoryId
          ? "ready"
          : "needs_game",
      error: null,
      importedClipId: null,
    });
  }

  for (const row of existing) {
    if (!seen.has(row.clip.id)) rows.push(row);
  }

  return rows;
}

export function setTwitchRowCategory(
  rows: TwitchImportRow[],
  clipId: string,
  categoryId: string | null,
): TwitchImportRow[] {
  return rows.map((row) => {
    if (row.clip.id !== clipId) return row;
    const editable = row.status === "ready" || row.status === "needs_game";
    return {
      ...row,
      categoryId,
      status: editable ? (categoryId ? "ready" : "needs_game") : row.status,
      selected: editable && categoryId ? row.selected : row.selected,
    };
  });
}

export function setTwitchRowTitle(
  rows: TwitchImportRow[],
  clipId: string,
  title: string,
): TwitchImportRow[] {
  return rows.map((row) => (row.clip.id === clipId ? { ...row, title } : row));
}

export function toggleTwitchRowSelection(
  rows: TwitchImportRow[],
  clipId: string,
): TwitchImportRow[] {
  return rows.map((row) =>
    row.clip.id === clipId && isSelectable(row)
      ? { ...row, selected: !row.selected }
      : row,
  );
}

export function setAllTwitchRowsSelected(
  rows: TwitchImportRow[],
  selected: boolean,
): TwitchImportRow[] {
  return rows.map((row) => (isSelectable(row) ? { ...row, selected } : row));
}

/** Rows the "Add to library" action will import: selected, not yet imported, with a game and a title. */
export function importableTwitchRows(rows: TwitchImportRow[]) {
  return rows.filter(
    (row) =>
      row.selected &&
      row.status === "ready" &&
      row.categoryId !== null &&
      row.title.trim().length > 0,
  );
}

export function isSelectable(row: TwitchImportRow) {
  return row.status === "ready" || row.status === "needs_game";
}

/** Rows the import can still assign a game to with one click: Twitch knows the game but the library lacks it. */
export function twitchGamesToAdd(rows: TwitchImportRow[]) {
  const games = new Map<
    number,
    { igdbId: number; name: string; count: number }
  >();
  for (const row of rows) {
    if (row.status !== "needs_game" || row.clip.igdbId === null) continue;
    const igdbId = row.clip.igdbId;
    const existing = games.get(igdbId);
    if (existing) existing.count += 1;
    else
      games.set(igdbId, {
        igdbId,
        name: row.clip.gameName ?? twitchImportCopy.thisGame,
        count: 1,
      });
  }
  return [...games.values()];
}
