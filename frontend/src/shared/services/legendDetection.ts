import type {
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

/** The clips an eval got wrong or failed on. */
export async function fetchLegendEvalMisses(
  evalId: string,
): Promise<LegendEvalMiss[]> {
  return createLegendDetectionApi().getLegendEvalMisses({ evalId });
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

/** Records the legends actually in a clip; a null player legend means it can't be identified. */
export async function setLegendLabel(
  clipId: string,
  playerLegend: string | null,
  teammateLegends: string[],
): Promise<void> {
  await createLegendDetectionApi().setLegendDetectionLabel({
    clipId,
    setLegendDetectionLabelRequest: { playerLegend, teammateLegends },
  });
}

export async function deleteLegendLabel(clipId: string): Promise<void> {
  await createLegendDetectionApi().deleteLegendDetectionLabel({ clipId });
}

/** Every Apex Legends clip with its saved label and the result Reelshelf currently uses for it. */
export async function fetchLegendBaseline(): Promise<LegendBaselineClip[]> {
  return createLegendDetectionApi().getLegendDetectionBaseline();
}

/** The owner's legend for one clip; null means it can't be identified from the clip. */
export type PlayerLabel = { clipId: string; playerLegend: string | null };

/** Saves the owner's legend on many clips at once, keeping any teammate legends; returns how many were saved. */
export async function setLegendPlayerLabels(
  labels: PlayerLabel[],
): Promise<number> {
  const response =
    await createLegendDetectionApi().setLegendDetectionPlayerLabels({
      setLegendDetectionPlayerLabelsRequest: { labels },
    });
  return response.saved;
}

/** Removes the labels of many clips at once; returns how many there were. */
export async function clearLegendLabels(clipIds: string[]): Promise<number> {
  const response = await createLegendDetectionApi().clearLegendDetectionLabels({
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
