import { describe, expect, it } from "vitest";
import type {
  LegendDetectionReviewClip,
  LegendDetectionRun,
} from "@/shared/services/legendDetection";
import {
  cachedShare,
  confidenceTone,
  countByFilter,
  formatAccuracy,
  formatApexMap,
  formatApexMode,
  formatConfidence,
  labelVerdict,
  matchesFilter,
  needsReview,
  reviewTone,
} from "./legendReview";

function run(overrides: Partial<LegendDetectionRun> = {}): LegendDetectionRun {
  return {
    id: "run",
    clipId: "clip",
    trigger: "auto",
    provider: "openai",
    model: "gpt-6-luna",
    reasoningEffort: null,
    promptVersion: "abc",
    status: "succeeded",
    attempts: 1,
    frameCount: 6,
    hudDetected: true,
    playerLegend: "Horizon",
    playerLegendConfidence: 0.99,
    playerName: "Cosmic",
    playerNameConfidence: 0.99,
    teammates: [
      {
        slot: 1,
        name: "Jonesy",
        legend: "Gibraltar",
        nameConfidence: 0.5,
        legendConfidence: 0.98,
      },
    ],
    apexMap: null,
    apexMapConfidence: null,
    apexMode: null,
    apexModeConfidence: null,
    rawResponse: "{}",
    inputTokens: 17000,
    cachedInputTokens: 0,
    outputTokens: 200,
    durationMs: 5000,
    error: null,
    createdAt: new Date(),
    completedAt: new Date(),
    ...overrides,
  };
}

function clip(
  latestRun: LegendDetectionRun | null,
  label: LegendDetectionReviewClip["label"] = null,
): LegendDetectionReviewClip {
  return {
    clipId: "clip",
    title: "Clip",
    ownerName: "Owner",
    createdAt: new Date(),
    lengthSeconds: 30,
    videoStatus: "ready",
    sources: [
      {
        url: "https://media.example/clips/clip/v1/av1.mp4",
        type: "video/mp4",
      },
    ],
    frameUrls: [],
    latestRun,
    runCount: latestRun ? 1 : 0,
    label,
  };
}

describe("needsReview", () => {
  it("passes confident full or player-only runs and ignores empty teammate slots", () => {
    expect(needsReview(run())).toBe(false);
    expect(
      needsReview(
        run({ playerName: null, playerNameConfidence: null, teammates: null }),
      ),
    ).toBe(false);
    expect(
      needsReview(
        run({
          teammates: [
            {
              slot: 2,
              name: null,
              legend: null,
              nameConfidence: 0,
              legendConfidence: 0,
            },
          ],
        }),
      ),
    ).toBe(false);
  });

  it("flags a missed HUD, a missing player legend, or a low-confidence legend", () => {
    expect(needsReview(run({ hudDetected: false }))).toBe(true);
    expect(needsReview(run({ playerLegend: null }))).toBe(true);
    expect(needsReview(run({ playerLegendConfidence: 0.7 }))).toBe(true);
    expect(
      needsReview(
        run({
          teammates: [
            {
              slot: 1,
              name: null,
              legend: "Wraith",
              nameConfidence: 0,
              legendConfidence: 0.4,
            },
          ],
        }),
      ),
    ).toBe(true);
  });
});

describe("filters", () => {
  const clips = [
    clip(run()),
    clip(run({ playerLegendConfidence: 0.5 })),
    clip(run({ status: "failed", hudDetected: null, playerLegend: null })),
    clip(run({ status: "pending", hudDetected: null, playerLegend: null })),
    clip(null),
  ];

  it("places every clip under its status filter and excludes active runs from needs-review", () => {
    expect(countByFilter(clips)).toEqual({
      all: 5,
      "needs-review": 1,
      confident: 1,
      failed: 1,
      active: 1,
      "not-run": 1,
      unlabelled: 2,
      wrong: 0,
    });
    expect(matchesFilter(clips[3], "needs-review")).toBe(false);
  });

  it("finds labelled clips the latest run got wrong", () => {
    const labelled = clip(run(), {
      playerLegend: "Horizon",
      teammateLegends: ["Wraith"],
      labelledAt: new Date(),
    });
    expect(matchesFilter(labelled, "wrong")).toBe(true);
    expect(matchesFilter(labelled, "unlabelled")).toBe(false);
  });
});

describe("labelVerdict", () => {
  const label = (playerLegend: string | null, teammateLegends: string[]) => ({
    playerLegend,
    teammateLegends,
    labelledAt: new Date(),
  });

  it("matches owner exactly, teammates in any order, and empty results for unidentifiable clips", () => {
    const squad = run({
      teammates: [
        {
          slot: 1,
          name: null,
          legend: "Wraith",
          nameConfidence: 0,
          legendConfidence: 0.9,
        },
        {
          slot: 2,
          name: null,
          legend: "Gibraltar",
          nameConfidence: 0,
          legendConfidence: 0.9,
        },
      ],
    });
    expect(labelVerdict(squad, label("Horizon", ["Gibraltar", "Wraith"]))).toBe(
      "correct",
    );
    expect(labelVerdict(squad, label("Ash", ["Gibraltar", "Wraith"]))).toBe(
      "wrong",
    );
    expect(labelVerdict(squad, label("Horizon", ["Wraith"]))).toBe("wrong");
    expect(
      labelVerdict(run({ playerLegend: null, teammates: [] }), label(null, [])),
    ).toBe("correct");
  });

  it("judges player-only runs without teammates and returns null without a label or succeeded run", () => {
    const playerOnly = run({ teammates: null });
    expect(labelVerdict(playerOnly, label("Horizon", ["Wraith"]))).toBe(
      "correct",
    );
    expect(labelVerdict(playerOnly, label("Ash", ["Wraith"]))).toBe("wrong");

    expect(labelVerdict(run(), null)).toBeNull();
    expect(
      labelVerdict(run({ status: "failed" }), label("Horizon", [])),
    ).toBeNull();
    expect(labelVerdict(null, label("Horizon", []))).toBeNull();
  });
});

describe("reviewTone and formatting", () => {
  it("picks accent only when nothing needs review, else neutral or danger", () => {
    expect(reviewTone(run())).toBe("accent");
    expect(
      reviewTone(
        run({
          teammates: [
            {
              slot: 1,
              name: null,
              legend: "Wraith",
              nameConfidence: 0,
              legendConfidence: 0.5,
            },
          ],
        }),
      ),
    ).toBe("neutral");
    expect(reviewTone(run({ playerLegend: null }))).toBe("danger");
    expect(reviewTone(run({ playerLegendConfidence: 0.3 }))).toBe("danger");
  });

  it("formats confidence, tone, accuracy, and cached input token share", () => {
    expect(formatConfidence(0.987)).toBe("99%");
    expect(formatConfidence(null)).toBe("–");
    expect(confidenceTone(0.95)).toBe("accent");
    expect(confidenceTone(0.7)).toBe("neutral");
    expect(confidenceTone(0.3)).toBe("danger");

    expect(formatAccuracy(46, 50)).toBe("92%");
    expect(formatAccuracy(0, 0)).toBe("–");

    expect(
      cachedShare({ inputTokens: 20_000, cachedInputTokens: 15_000 }),
    ).toBe(0.75);
    expect(cachedShare({ inputTokens: 0, cachedInputTokens: 0 })).toBe(0);

    expect(formatApexMap("worlds_edge")).toBe("World's Edge");
    expect(formatApexMap(null)).toBeNull();
    expect(formatApexMode("battle_royale_ranked")).toBe("Ranked BR");
    expect(formatApexMode(undefined)).toBeNull();
  });

  it("checks map and mode against labels when present on both run and label", () => {
    const geminiRun = run({
      teammates: null,
      apexMap: "worlds_edge",
      apexMapConfidence: 0.94,
      apexMode: "battle_royale_ranked",
      apexModeConfidence: 0.91,
    });
    expect(
      labelVerdict(geminiRun, {
        playerLegend: "Horizon",
        teammateLegends: [],
        labelledAt: new Date(),
        legendLabelled: true,
        apexMap: "worlds_edge",
        apexMapLabelledAt: new Date(),
        apexMode: "battle_royale_ranked",
        apexModeLabelledAt: new Date(),
      }),
    ).toBe("correct");
    expect(
      labelVerdict(geminiRun, {
        playerLegend: "Horizon",
        teammateLegends: [],
        labelledAt: new Date(),
        legendLabelled: true,
        apexMap: "kings_canyon",
        apexMapLabelledAt: new Date(),
      }),
    ).toBe("wrong");
  });
});
