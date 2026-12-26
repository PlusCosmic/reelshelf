import { createFileRoute, Link, useNavigate } from "@tanstack/react-router";
import { useMemo } from "react";
import { Chip } from "@pluscosmic/ui";
import {
  AccuracyCostChart,
  CascadePanel,
  EvalForm,
  EvalMisses,
  EvalTable,
  PriceTable,
} from "@/components/LegendDetection/Evals";
import { commonCopy } from "@/copy/common";
import { legendDetectionCopy } from "@/copy/legendDetection";
import {
  useCurrentUser,
  useLegendBaseline,
  useLegendEvals,
} from "@/hooks/queries";
import type { ApexField } from "@/shared/services/legendDetection";

type LegendEvalsSearch = { eval?: string; metric?: ApexField };

const copy = legendDetectionCopy.evals;
const metrics: readonly ApexField[] = ["legend", "map", "mode"];

export const Route = createFileRoute("/legend-detection_/evals")({
  component: LegendEvalsRoute,
  validateSearch: (search: Record<string, unknown>): LegendEvalsSearch => ({
    eval: typeof search.eval === "string" ? search.eval : undefined,
    metric:
      search.metric === "legend" ||
      search.metric === "map" ||
      search.metric === "mode"
        ? search.metric
        : undefined,
  }),
});

function LegendEvalsRoute() {
  const { data: user, isLoading } = useCurrentUser();

  if (isLoading)
    return <div className="rs-section rs-empty">{commonCopy.loading}</div>;
  if (!user?.isAdmin)
    return <div className="rs-section rs-empty">{copy.adminsOnly}</div>;
  return <LegendEvals />;
}

function LegendEvals() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const metric: ApexField = search.metric ?? "legend";
  const evalsQuery = useLegendEvals();
  const evals = useMemo(() => evalsQuery.data ?? [], [evalsQuery.data]);
  const baseline = useLegendBaseline();
  const baselineClips = (baseline.data ?? []).filter(
    (clip) =>
      clip.label !== null || clip.mapLabel != null || clip.modeLabel != null,
  ).length;
  const selected =
    evals.find((evaluation) => evaluation.id === search.eval) ?? evals[0];

  const select = (evalId: string) =>
    void navigate({
      search: (previous) => ({ ...previous, eval: evalId }),
      replace: true,
    });
  const setMetric = (nextMetric: ApexField) =>
    void navigate({
      search: (previous) => ({
        ...previous,
        metric: nextMetric === "legend" ? undefined : nextMetric,
      }),
      replace: true,
    });

  return (
    <div className="rs-legend-page">
      <header className="rs-legend-header">
        <div>
          <div className="rs-eyebrow">{copy.eyebrow}</div>
          <h1 className="rs-display rs-h2">{copy.title}</h1>
          <p className="rs-meta rs-baseline-intro">{copy.intro}</p>
        </div>
        <div className="rs-legend-backfill">
          <Link to="/legend-detection/baseline" className="rs-meta">
            {copy.baselineLink(baselineClips)}
          </Link>
          <Link to="/legend-detection" className="rs-meta">
            {legendDetectionCopy.backToReview}
          </Link>
        </div>
      </header>

      <EvalForm
        evals={evals}
        baselineClips={baselineClips}
        onCreated={select}
      />

      {evalsQuery.isLoading ? (
        <div className="rs-empty">{copy.loading}</div>
      ) : evalsQuery.isError ? (
        <div className="rs-empty">{copy.notLoaded}</div>
      ) : evals.length === 0 ? (
        <div className="rs-empty">{copy.empty}</div>
      ) : (
        <>
          <div
            className="rs-chip-row rs-eval-toolbar"
            role="group"
            aria-label={copy.table.metricLabel}
          >
            {metrics.map((item) => (
              <Chip
                key={item}
                active={metric === item}
                onClick={() => setMetric(item)}
              >
                {legendDetectionCopy.fields[item]}
              </Chip>
            ))}
          </div>
          <EvalTable
            evals={evals}
            metric={metric}
            selectedId={selected?.id}
            onSelect={select}
          />
          <div className="rs-eval-columns">
            <section className="rs-eval-panel">
              <h2 className="rs-eval-heading">{copy.chartHeading}</h2>
              <AccuracyCostChart
                evals={evals}
                metric={metric}
                selectedId={selected?.id}
                onSelect={select}
              />
            </section>
            <PriceTable />
          </div>
          <CascadePanel evals={evals} />
          {selected ? (
            <EvalMisses
              key={`${selected.id}/${metric}`}
              evaluation={selected}
              metric={metric}
            />
          ) : null}
        </>
      )}
    </div>
  );
}
