import type {
  ApexContextBaselineLabel,
  ApexContextLabel,
  DetectedTeammate,
  LegendCascade,
  LegendCascadeClip,
  LegendBaselineClip,
  LegendEval,
  LegendEvalMiss,
  LegendModelPrice,
  LegendDetectionLabel,
  LegendDetectionReviewClip,
  LegendDetectionRun,
  LegendDetectionUsage,
} from "@/api-client";
import { apiConfig } from "../config/apiConfig";
import { createLegendDetectionApi } from "./apiClients";

export type {
  ApexContextBaselineLabel,
  ApexContextLabel,
  DetectedTeammate,
  LegendCascade,
  LegendCascadeClip,
  LegendBaselineClip,
  LegendEval,
  LegendEvalMiss,
  LegendModelPrice,
  LegendDetectionLabel,
  LegendDetectionReviewClip,
  LegendDetectionRun,
  LegendDetectionUsage,
};

/** The Apex clip attributes tracked across detection, baseline, and evals. */
export type ApexField = "legend" | "map" | "mode";

/** Every owner's Apex Legends clips, each with its latest detection run. */
export async function fetchLegendReviewClips(): Promise<
  LegendDetectionReviewClip[]
> {
  return createLegendDetectionApi().getLegendDetectionReviewClips();
}

/** Every run for a clip, newest first. */
export async function fetchLegendRuns(
  clipId: string,
): Promise<LegendDetectionRun[]> {
  return createLegendDetectionApi().getLegendDetectionRuns({ clipId });
}

export async function fetchLegendUsage(): Promise<LegendDetectionUsage[]> {
  return createLegendDetectionApi().getLegendDetectionUsage();
}

/** The Decisions APIs (OpenAI's, OpenRouter's, and Gemini's): each has its own default model and takes no reasoning effort. */
export const decisionsProviders: readonly string[] = [
  "openai-decisions",
  "openrouter-decisions",
  "gemini-decisions-video",
  "gemini-decisions-hybrid",
];

/** Which provider, model and reasoning effort to run; null uses the configured default. */
export type LegendRunOptions = {
  provider: string | null;
  model: string | null;
  reasoningEffort: string | null;
};

/** Queues another run for a clip. */
export async function queueLegendRun(
  clipId: string,
  options: LegendRunOptions,
): Promise<LegendDetectionRun> {
  return createLegendDetectionApi().queueLegendDetectionRun({
    clipId,
    queueLegendDetectionRunRequest: options,
  });
}

/** Every eval with its results, newest first. */
export async function fetchLegendEvals(): Promise<LegendEval[]> {
  return createLegendDetectionApi().getLegendEvals();
}

/** Runs a provider, model and effort on every clip in the baseline; returns the new eval's id. */
export async function createLegendEval(
  options: LegendRunOptions,
): Promise<string> {
  const response = await createLegendDetectionApi().createLegendEval({
    queueLegendDetectionRunRequest: options,
  });
  return response.evalId;
}

/** Deletes an eval with its runs, including any still queued. */
export async function deleteLegendEval(evalId: string): Promise<void> {
  await createLegendDetectionApi().deleteLegendEval({ evalId });
}

/** Two evals' answers clip by clip, for working out a cascade from the first to the second. */
export async function fetchLegendCascade(
  first: string,
  escalation: string,
): Promise<LegendCascade> {
  return createLegendDetectionApi().getLegendEvalCascade({ first, escalation });
}

/** The clips an eval got wrong or failed on for the given field. */
export async function fetchLegendEvalMisses(
  evalId: string,
  field: ApexField = "legend",
): Promise<LegendEvalMiss[]> {
  return createLegendDetectionApi().getLegendEvalMisses({ evalId, field });
}

/** Prices set so far, plus an empty one for each model an eval used that has none. */
export async function fetchLegendModelPrices(): Promise<LegendModelPrice[]> {
  return createLegendDetectionApi().getLegendModelPrices();
}

export async function setLegendModelPrice(
  price: LegendModelPrice,
): Promise<void> {
  await createLegendDetectionApi().setLegendModelPrice({
    legendModelPrice: price,
  });
}

/** The providers with an API key, which a run can be queued against. */
export async function fetchLegendProviders(): Promise<string[]> {
  return createLegendDetectionApi().getLegendDetectionProviders();
}

/**
 * Queues the automatic run for every Apex Legends clip that has never had one, at the given reasoning effort or
 * the configured default when null.
 */
export async function backfillLegendDetection(
  reasoningEffort: string | null,
): Promise<number> {
  const response = await createLegendDetectionApi().backfillLegendDetection({
    backfillLegendDetectionRequest: { reasoningEffort },
  });
  return response.queued;
}

/** The reasoning efforts a run can ask for; not every model accepts every one. */
export async function fetchLegendReasoningEfforts(): Promise<string[]> {
  return createLegendDetectionApi().getLegendDetectionReasoningEfforts();
}

/** Archives every run so the backfill starts from scratch; usage totals keep the archived runs. */
export async function archiveLegendRuns(): Promise<number> {
  const response =
    await createLegendDetectionApi().archiveLegendDetectionRuns();
  return response.archived;
}

/** The legends on the reference sheet, spelled as labels and results use them. */
export async function fetchLegendNames(): Promise<string[]> {
  return createLegendDetectionApi().getLegendDetectionLegends();
}

/** The canonical Apex Legends map keys used in detection results and labels. */
export async function fetchApexMaps(): Promise<string[]> {
  return createLegendDetectionApi().getLegendDetectionMaps();
}

/** The canonical Apex Legends mode keys used in detection results and labels. */
export async function fetchApexModes(): Promise<string[]> {
  return createLegendDetectionApi().getLegendDetectionModes();
}

/** Records the legends (and optionally map and mode) actually in a clip. */
export async function setLegendLabel(
  clipId: string,
  playerLegend: string | null,
  teammateLegends: string[],
  apexMap?: string | null,
  apexMode?: string | null,
): Promise<void> {
  await createLegendDetectionApi().setLegendDetectionLabel({
    clipId,
    setLegendDetectionLabelRequest: {
      playerLegend,
      teammateLegends,
      apexMap: apexMap ?? null,
      apexMode: apexMode ?? null,
    },
  });
}

export async function deleteLegendLabel(clipId: string): Promise<void> {
  await createLegendDetectionApi().deleteLegendDetectionLabel({ clipId });
}

/** Every Apex Legends clip with its saved labels and the result Reelshelf currently uses for it. */
export async function fetchLegendBaseline(): Promise<LegendBaselineClip[]> {
  return createLegendDetectionApi().getLegendDetectionBaseline();
}

/** The owner's legend for one clip; null means it can't be identified from the clip. */
export type PlayerLabel = { clipId: string; playerLegend: string | null };

/** Saves the owner's legend on many clips at once, keeping any teammate, map and mode labels. */
export async function setLegendPlayerLabels(
  labels: PlayerLabel[],
): Promise<number> {
  const response =
    await createLegendDetectionApi().setLegendDetectionPlayerLabels({
      setLegendDetectionPlayerLabelsRequest: { labels },
    });
  return response.saved;
}

/** Removes the legend labels of many clips at once; returns how many there were. */
export async function clearLegendLabels(clipIds: string[]): Promise<number> {
  const response = await createLegendDetectionApi().clearLegendDetectionLabels({
    clearLegendDetectionLabelsRequest: { clipIds },
  });
  return response.cleared;
}

/** Saves the Apex map label on many clips at once. */
export async function setLegendMapLabels(
  labels: ApexContextLabel[],
): Promise<number> {
  const response = await createLegendDetectionApi().setLegendDetectionMapLabels(
    {
      setApexContextLabelsRequest: { labels },
    },
  );
  return response.saved;
}

/** Removes the Apex map labels of many clips at once. */
export async function clearLegendMapLabels(clipIds: string[]): Promise<number> {
  const response =
    await createLegendDetectionApi().clearLegendDetectionMapLabels({
      clearLegendDetectionLabelsRequest: { clipIds },
    });
  return response.cleared;
}

/** Saves the Apex mode label on many clips at once. */
export async function setLegendModeLabels(
  labels: ApexContextLabel[],
): Promise<number> {
  const response =
    await createLegendDetectionApi().setLegendDetectionModeLabels({
      setApexContextLabelsRequest: { labels },
    });
  return response.saved;
}

/** Removes the Apex mode labels of many clips at once. */
export async function clearLegendModeLabels(
  clipIds: string[],
): Promise<number> {
  const response =
    await createLegendDetectionApi().clearLegendDetectionModeLabels({
      clearLegendDetectionLabelsRequest: { clipIds },
    });
  return response.cleared;
}

/**
 * The reference sheet the model is sent: two rows of labelled portraits in the order of the legend names, so a
 * legend's portrait can be cut out of it with CSS.
 */
export const legendReferenceSheetUrl = `${apiConfig.baseUrl}/api/legend-detection/reference-sheet`;

export function isRunActive(run: LegendDetectionRun | null | undefined) {
  return run?.status === "pending" || run?.status === "running";
}
