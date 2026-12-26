import type {
  ApexField,
  LegendEval,
  LegendEvalMiss,
} from "@/shared/services/legendDetection";
import { runsCopy } from "@/copy/runs";

/**
 * The 95% Wilson interval for k correct out of n, which stays inside 0–1 and is honest at small n. At a few hundred
 * clips it is around ±3–5 points, so evals a point or two apart are effectively tied.
 */
export function wilsonInterval(k: number, n: number): [number, number] {
  if (n === 0) return [0, 1];
  const z = 1.96;
  const p = k / n;
  const denominator = 1 + (z * z) / n;
  const centre = (p + (z * z) / (2 * n)) / denominator;
  const half =
    (z * Math.sqrt((p * (1 - p)) / n + (z * z) / (4 * n * n))) / denominator;
  return [Math.max(0, centre - half), Math.min(1, centre + half)];
}

/** Scored, correct and confident-mistake counts for one metric on an eval. */
export function evalMetricCounts(
  evaluation: LegendEval,
  metric: ApexField = "legend",
) {
  if (metric === "map") {
    return {
      scored: evaluation.mapScored,
      correct: evaluation.mapCorrect,
      confidentMistakes: evaluation.mapConfidentMistakes,
    };
  }
  if (metric === "mode") {
    return {
      scored: evaluation.modeScored,
      correct: evaluation.modeCorrect,
      confidentMistakes: evaluation.modeConfidentMistakes,
    };
  }
  return {
    scored: evaluation.scored,
    correct: evaluation.correct,
    confidentMistakes: evaluation.confidentMistakes,
  };
}

/** Share of scored runs that were right for `metric`; null until a run has been scored. */
export function accuracy(evaluation: LegendEval, metric: ApexField = "legend") {
  const { scored, correct } = evalMetricCounts(evaluation, metric);
  return scored > 0 ? correct / scored : null;
}

/** What 1,000 clips would cost at this eval's rate, from its succeeded runs. */
export function costPerThousand(evaluation: LegendEval) {
  if (evaluation.costUsd === null || evaluation.succeeded === 0) return null;
  return (evaluation.costUsd / evaluation.succeeded) * 1000;
}

export function formatUsd(value: number) {
  const { usd } = runsCopy.units;
  if (value === 0) return usd(0);
  if (value < 0.01) return usd(value.toFixed(4));
  if (value < 10) return usd(value.toFixed(2));
  return usd(value.toFixed(1));
}

export function formatSeconds(ms: number | null) {
  return ms === null ? "—" : runsCopy.units.durationMs(ms);
}

export function formatWall(seconds: number | null) {
  if (seconds === null) return "—";
  if (seconds < 90) return runsCopy.units.seconds(seconds);
  const minutes = Math.round(seconds / 60);
  return minutes < 90
    ? runsCopy.units.minutes(minutes)
    : runsCopy.units.hoursMinutes(Math.floor(minutes / 60), minutes % 60);
}

export function evalName(evaluation: LegendEval) {
  return evaluation.reasoningEffort
    ? `${evaluation.model} · ${evaluation.reasoningEffort}`
    : evaluation.model;
}

/**
 * What an eval of this provider and model would cost and take on `clips` clips, from the most recent finished eval
 * of the same pair; null when there is none to go on.
 */
export function estimateEval(
  evals: LegendEval[],
  provider: string,
  model: string,
  clips: number,
) {
  const previous = evals.find(
    (evaluation) =>
      evaluation.provider === provider &&
      evaluation.model === model &&
      evaluation.queued === 0 &&
      evaluation.succeeded > 0,
  );
  if (!previous) return null;
  const perClip =
    previous.costUsd === null ? null : previous.costUsd / previous.succeeded;
  return {
    costUsd: perClip === null ? null : perClip * clips,
    wallSeconds:
      previous.wallSeconds === null
        ? null
        : Math.round((previous.wallSeconds / previous.runs) * clips),
  };
}

/** The most frequent label → answer mix-ups among an eval's wrong answers, failures left out. */
export function confusionPairs(
  misses: LegendEvalMiss[],
  metric: ApexField = "legend",
  limit = 6,
) {
  const counts = new Map<
    string,
    { label: string | null; said: string | null; count: number }
  >();
  for (const miss of misses) {
    if (miss.status !== "succeeded") continue;
    const label =
      metric === "map"
        ? (miss.labelApexMap ?? null)
        : metric === "mode"
          ? (miss.labelApexMode ?? null)
          : miss.labelLegend;
    const said =
      metric === "map"
        ? (miss.apexMap ?? null)
        : metric === "mode"
          ? (miss.apexMode ?? null)
          : miss.playerLegend;
    const key = `${label ?? ""}→${said ?? ""}`;
    const entry = counts.get(key) ?? { label, said, count: 0 };
    entry.count += 1;
    counts.set(key, entry);
  }
  return [...counts.values()].sort((a, b) => b.count - a.count).slice(0, limit);
}
