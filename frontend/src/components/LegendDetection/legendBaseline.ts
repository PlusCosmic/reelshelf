import type {
  ApexContextLabel,
  ApexField,
  LegendBaselineClip,
} from "@/shared/services/legendDetection";

/** Clips no run has answered yet, which need a value picked by hand. */
export const noResultKey = "__no-result";
/** Clips whose owner's legend can't be identified, by label or by the current result. */
export const cantTellKey = "__cant-tell";
/** Canonical key for an unknown map or mode. */
export const unknownKey = "unknown";

/** Results below this are flagged on the page, matching the review page's confident-mistake threshold. */
export const lowConfidenceBelow = 0.8;

/** Where a clip's answer comes from: its saved label, the current result, or neither yet. */
export type AnswerSource = "label" | "result" | "none";

export type BaselineTile = {
  clip: LegendBaselineClip;
  /** The saved label, or the current result's legend until the clip is labelled; null is can't tell. */
  answer: string | null;
  source: AnswerSource;
  /** The current result's confidence, shown until the clip is labelled. */
  confidence: number | null;
  confirmed: boolean;
  /** Labelled differently from its group during this visit, so it stays where it was found. */
  moved: boolean;
};

export type BaselineGroup = {
  key: string;
  /** The group's legend; null for the can't-tell and no-result groups. */
  legend: string | null;
  tiles: BaselineTile[];
  total: number;
  /** Tiles a confirm would save: shown, unlabelled and not already moved. */
  pending: BaselineTile[];
  movedCount: number;
  lowestConfidence: number | null;
  done: boolean;
};

export function isConfirmedForField(
  clip: LegendBaselineClip,
  field: ApexField = "legend",
) {
  if (field === "map") return clip.mapLabel != null;
  if (field === "mode") return clip.modeLabel != null;
  return clip.label !== null;
}

export function answerOf(
  clip: LegendBaselineClip,
  field: ApexField = "legend",
): {
  answer: string | null;
  source: AnswerSource;
  confidence: number | null;
} {
  if (field === "map") {
    if (clip.mapLabel)
      return {
        answer: clip.mapLabel.value,
        source: "label",
        confidence: null,
      };
    if (clip.result?.apexMap)
      return {
        answer: clip.result.apexMap,
        source: "result",
        confidence: clip.result.apexMapConfidence ?? null,
      };
    return { answer: null, source: "none", confidence: null };
  }
  if (field === "mode") {
    if (clip.modeLabel)
      return {
        answer: clip.modeLabel.value,
        source: "label",
        confidence: null,
      };
    if (clip.result?.apexMode)
      return {
        answer: clip.result.apexMode,
        source: "result",
        confidence: clip.result.apexModeConfidence ?? null,
      };
    return { answer: null, source: "none", confidence: null };
  }
  if (clip.label)
    return {
      answer: clip.label.playerLegend,
      source: "label",
      confidence: null,
    };
  if (clip.result)
    return {
      answer: clip.result.playerLegend,
      source: "result",
      confidence: clip.result.confidence,
    };
  return { answer: null, source: "none", confidence: null };
}

export function groupKeyOf(
  answer: string | null,
  source: AnswerSource,
  field: ApexField = "legend",
) {
  if (source === "none") return noResultKey;
  if (field === "legend") return answer ?? cantTellKey;
  return answer ?? unknownKey;
}

/**
 * Groups clips by their answer for `field`, so a page of one legend/map/mode can be checked at a glance. Unconfirmed
 * groups come first: clips with no result, then can't tell / unknown, then the group with the least confident result.
 * A clip relabelled during this visit stays in the group it was found in (`origins`), so it doesn't jump away
 * mid-scan. Confirmed clips are shown only with `showConfirmed`; groups with nothing to show are left out.
 */
export function buildGroups(
  clips: LegendBaselineClip[],
  origins: ReadonlyMap<string, string>,
  showConfirmed: boolean,
  field: ApexField = "legend",
): BaselineGroup[] {
  const byKey = new Map<string, BaselineTile[]>();
  for (const clip of clips) {
    const { answer, source, confidence } = answerOf(clip, field);
    const ownKey = groupKeyOf(answer, source, field);
    const key = origins.get(clip.clipId) ?? ownKey;
    const tile: BaselineTile = {
      clip,
      answer,
      source,
      confidence,
      confirmed: isConfirmedForField(clip, field),
      moved: key !== ownKey,
    };
    byKey.set(key, [...(byKey.get(key) ?? []), tile]);
  }

  const groups: BaselineGroup[] = [];
  for (const [key, all] of byKey) {
    const tiles = all
      .filter((tile) => showConfirmed || !tile.confirmed || tile.moved)
      .sort(
        (a, b) =>
          (a.confidence ?? 1) - (b.confidence ?? 1) ||
          a.clip.createdAt.getTime() - b.clip.createdAt.getTime(),
      );
    const pending = tiles.filter((tile) => !tile.confirmed);
    const confidences = pending
      .map((tile) => tile.confidence)
      .filter((value): value is number => value !== null);
    const done = all.every((tile) => tile.confirmed);
    if (tiles.length === 0 && !(showConfirmed && done)) continue;
    groups.push({
      key,
      legend:
        field === "legend" && key !== noResultKey && key !== cantTellKey
          ? key
          : null,
      tiles,
      total: all.length,
      pending,
      movedCount: all.filter((tile) => tile.moved).length,
      lowestConfidence: confidences.length ? Math.min(...confidences) : null,
      done,
    });
  }

  const rank = (group: BaselineGroup) =>
    group.done
      ? 3
      : group.key === noResultKey
        ? 0
        : group.key === cantTellKey || group.key === unknownKey
          ? 1
          : 2;
  return groups.sort(
    (a, b) =>
      rank(a) - rank(b) ||
      (a.lowestConfidence ?? 1) - (b.lowestConfidence ?? 1) ||
      a.key.localeCompare(b.key),
  );
}

/** The legend labels that confirming a group saves: each shown, unlabelled clip with its answer as it stands. */
export function confirmLabels(group: BaselineGroup) {
  return group.pending.map((tile) => ({
    clipId: tile.clip.clipId,
    playerLegend: tile.answer,
  }));
}

/** The map or mode labels that confirming a group saves; clips with no result confirm as `unknown`. */
export function confirmContextLabels(group: BaselineGroup): ApexContextLabel[] {
  return group.pending.map((tile) => ({
    clipId: tile.clip.clipId,
    value: tile.answer ?? unknownKey,
  }));
}

/** Options whose formatted label (or raw key) has a word starting with the query; then any containing it. */
export function matchOptions(
  options: string[],
  query: string,
  formatLabel: (option: string) => string = (option) => option,
) {
  const q = query.trim().toLowerCase();
  if (!q) return options;
  const starts = options.filter((option) => {
    const label = formatLabel(option).toLowerCase();
    const raw = option.toLowerCase();
    return (
      label.split(/[\s/_-]+/).some((word) => word.startsWith(q)) ||
      raw.split(/[\s/_-]+/).some((word) => word.startsWith(q))
    );
  });
  const contains = options.filter((option) => {
    if (starts.includes(option)) return false;
    return (
      formatLabel(option).toLowerCase().includes(q) ||
      option.toLowerCase().includes(q)
    );
  });
  return [...starts, ...contains];
}

/** Legends whose name, or a word in it, starts with the query; then any containing it. */
export function matchLegends(legends: string[], query: string) {
  return matchOptions(legends, query);
}
