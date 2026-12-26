import { describe, expect, it } from "vitest";
import type { LegendBaselineClip } from "@/shared/services/legendDetection";
import {
  answerOf,
  buildGroups,
  cantTellKey,
  confirmContextLabels,
  confirmLabels,
  matchLegends,
  matchOptions,
  noResultKey,
  unknownKey,
} from "./legendBaseline";

let next = 0;
function clip(
  answer: {
    label?: string | null;
    result?: string | null;
    confidence?: number;
    mapLabel?: string;
    mapResult?: string | null;
    mapConfidence?: number;
    modeLabel?: string;
    modeResult?: string | null;
    modeConfidence?: number;
  },
  id = `clip-${++next}`,
): LegendBaselineClip {
  return {
    clipId: id,
    title: id,
    ownerName: "Owner",
    createdAt: new Date(2026, 8, next),
    frameUrls: [],
    label:
      answer.label === undefined
        ? null
        : { playerLegend: answer.label, labelledAt: new Date(2026, 9, 1) },
    mapLabel:
      answer.mapLabel === undefined
        ? null
        : { value: answer.mapLabel, labelledAt: new Date(2026, 9, 2) },
    modeLabel:
      answer.modeLabel === undefined
        ? null
        : { value: answer.modeLabel, labelledAt: new Date(2026, 9, 2) },
    result:
      answer.result === undefined &&
      answer.mapResult === undefined &&
      answer.modeResult === undefined
        ? null
        : {
            playerLegend: answer.result ?? null,
            confidence: answer.confidence ?? 0.95,
            provider: "openai",
            model: "gpt-6-luna",
            hudDetected: answer.result !== null,
            apexMap: answer.mapResult ?? null,
            apexMapConfidence: answer.mapConfidence ?? null,
            apexMode: answer.modeResult ?? null,
            apexModeConfidence: answer.modeConfidence ?? null,
          },
  };
}

describe("answerOf", () => {
  it("prefers the label (including explicit can't-tell null) over the result, else none", () => {
    expect(answerOf(clip({ label: "Ash", result: "Wraith" }))).toEqual({
      answer: "Ash",
      source: "label",
      confidence: null,
    });
    expect(answerOf(clip({ label: null, result: "Wraith" }))).toEqual({
      answer: null,
      source: "label",
      confidence: null,
    });
    expect(answerOf(clip({ result: "Wraith", confidence: 0.6 }))).toEqual({
      answer: "Wraith",
      source: "result",
      confidence: 0.6,
    });
    expect(answerOf(clip({}))).toEqual({
      answer: null,
      source: "none",
      confidence: null,
    });
  });
});

describe("buildGroups", () => {
  it("orders unanswered and can't-tell first, then groups and tiles least confident first", () => {
    const sureWraith = clip({ result: "Wraith", confidence: 0.99 });
    const unsureWraith = clip({ result: "Wraith", confidence: 0.85 });
    const bloodhound = clip({ result: "Bloodhound", confidence: 0.62 });
    const groups = buildGroups(
      [sureWraith, unsureWraith, bloodhound, clip({ result: null }), clip({})],
      new Map(),
      false,
    );

    expect(groups.map((group) => group.key)).toEqual([
      noResultKey,
      cantTellKey,
      "Bloodhound",
      "Wraith",
    ]);
    const wraithGroup = groups[3];
    expect(wraithGroup.tiles.map((tile) => tile.clip.clipId)).toEqual([
      unsureWraith.clipId,
      sureWraith.clipId,
    ]);
    expect(wraithGroup.lowestConfidence).toBe(0.85);
  });

  it("hides confirmed clips and finished groups unless asked", () => {
    const clips = [
      clip({ label: "Wraith", result: "Wraith" }),
      clip({ result: "Wraith" }),
      clip({ label: "Ash" }),
    ];
    const hidden = buildGroups(clips, new Map(), false);
    expect(hidden.map((group) => group.key)).toEqual(["Wraith"]);
    expect(hidden[0].tiles).toHaveLength(1);
    expect(hidden[0].total).toBe(2);

    const shown = buildGroups(clips, new Map(), true);
    expect(shown.map((group) => group.key)).toEqual(["Wraith", "Ash"]);
    expect(shown[1].done).toBe(true);
  });

  it("keeps a relabelled clip in the group it was found in, and leaves it out of a confirm", () => {
    const moved = clip({ label: "Valkyrie", result: "Bloodhound" });
    const other = clip({ result: "Bloodhound", confidence: 0.9 });
    const [group] = buildGroups(
      [moved, other],
      new Map([[moved.clipId, "Bloodhound"]]),
      false,
    );
    expect(group.key).toBe("Bloodhound");
    expect(group.tiles.map((tile) => [tile.clip.clipId, tile.moved])).toEqual([
      [other.clipId, false],
      [moved.clipId, true],
    ]);
    expect(confirmLabels(group)).toEqual([
      { clipId: other.clipId, playerLegend: "Bloodhound" },
    ]);
  });
});

describe("matchLegends", () => {
  const legends = ["Mad Maggie", "Mirage", "Valkyrie", "Revenant", "Wraith"];

  it("matches word starts before inner substrings and returns all legends for an empty query", () => {
    expect(matchLegends(legends, "mag")).toEqual(["Mad Maggie"]);
    expect(matchLegends(legends, "ra")).toEqual(["Mirage", "Wraith"]);
    expect(matchLegends(legends, "re")).toEqual(["Revenant"]);
    expect(matchLegends(legends, "  ")).toEqual(legends);
  });
});

describe("map and mode baseline fields", () => {
  it("resolves map and mode independently from legend labels", () => {
    const labelledLegendOnly = clip({
      label: "Wraith",
      mapResult: "worlds_edge",
      mapConfidence: 0.88,
      modeResult: "battle_royale_ranked",
      modeConfidence: 0.93,
    });
    expect(answerOf(labelledLegendOnly, "map")).toEqual({
      answer: "worlds_edge",
      source: "result",
      confidence: 0.88,
    });
    expect(answerOf(labelledLegendOnly, "mode")).toEqual({
      answer: "battle_royale_ranked",
      source: "result",
      confidence: 0.93,
    });
    const groups = buildGroups([labelledLegendOnly], new Map(), false, "map");
    expect(groups.map((g) => g.key)).toEqual(["worlds_edge"]);
    expect(confirmContextLabels(groups[0])).toEqual([
      { clipId: labelledLegendOnly.clipId, value: "worlds_edge" },
    ]);
  });

  it("orders no-result and unknown first for map/mode and confirms unanswered clips as unknown", () => {
    const noMap = clip({});
    const unknownMap = clip({ mapResult: unknownKey, mapConfidence: 0.7 });
    const olympus = clip({ mapResult: "olympus", mapConfidence: 0.91 });
    const groups = buildGroups(
      [olympus, unknownMap, noMap],
      new Map(),
      false,
      "map",
    );
    expect(groups.map((g) => g.key)).toEqual([
      noResultKey,
      unknownKey,
      "olympus",
    ]);
    expect(confirmContextLabels(groups[0])).toEqual([
      { clipId: noMap.clipId, value: unknownKey },
    ]);
  });

  it("matches formatted labels and raw keys in matchOptions", () => {
    const maps = ["kings_canyon", "worlds_edge", "storm_point"];
    const labels: Record<string, string> = {
      kings_canyon: "Kings Canyon",
      worlds_edge: "World's Edge",
      storm_point: "Storm Point",
    };
    expect(matchOptions(maps, "edge", (k) => labels[k] ?? k)).toEqual([
      "worlds_edge",
    ]);
    expect(matchOptions(maps, "kc", (k) => labels[k] ?? k)).toEqual([]);
    expect(matchOptions(maps, "king", (k) => labels[k] ?? k)).toEqual([
      "kings_canyon",
    ]);
  });
});
