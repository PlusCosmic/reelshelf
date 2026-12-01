import { describe, expect, it } from "vitest";
import type { LegendBaselineClip } from "@/shared/services/legendDetection";
import {
  answerOf,
  buildGroups,
  cantTellKey,
  confirmLabels,
  matchLegends,
  noResultKey,
} from "./legendBaseline";

let next = 0;
function clip(
  answer: {
    label?: string | null;
    result?: string | null;
    confidence?: number;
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
    result:
      answer.result === undefined
        ? null
        : {
            playerLegend: answer.result,
            confidence: answer.confidence ?? 0.95,
            provider: "openai",
            model: "gpt-6-luna",
            hudDetected: answer.result !== null,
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
