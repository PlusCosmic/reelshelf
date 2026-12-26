import { useState } from "react";
import { Badge, Button, Select, type SelectOption } from "@pluscosmic/ui";
import {
  useApexMaps,
  useApexModes,
  useDeleteLegendLabel,
  useLegendNames,
  useSetLegendLabel,
} from "@/hooks/queries";
import type {
  LegendDetectionReviewClip,
  LegendDetectionRun,
} from "@/shared/services/legendDetection";
import { legendDetectionCopy } from "@/copy/legendDetection";
import {
  formatApexMap,
  formatApexMode,
  labelFromRun,
  labelVerdict,
} from "./legendReview";

const copy = legendDetectionCopy.label;

const none = "__none";
const unlabelled = "__unlabelled";

/**
 * The legends, map and mode actually in the clip, which every run is scored against. Starts from the saved label,
 * or the shown run's answer when there isn't one, so confirming a correct result is one click.
 */
export function LegendLabelEditor({
  clip,
  run,
}: {
  clip: LegendDetectionReviewClip;
  run: LegendDetectionRun | undefined;
}) {
  const legends = useLegendNames();
  const maps = useApexMaps();
  const modes = useApexModes();
  const setLabel = useSetLegendLabel();
  const clearLabel = useDeleteLegendLabel();
  const succeededRun = run?.status === "succeeded" ? run : undefined;
  const runLabel = succeededRun ? labelFromRun(succeededRun) : null;
  const legendInitial =
    clip.label && clip.label.legendLabelled !== false
      ? clip.label
      : (runLabel ?? {
          playerLegend: null,
          teammateLegends: [],
        });
  const initialMap = clip.label?.apexMapLabelledAt
    ? (clip.label.apexMap ?? unlabelled)
    : (runLabel?.apexMap ?? unlabelled);
  const initialMode = clip.label?.apexModeLabelledAt
    ? (clip.label.apexMode ?? unlabelled)
    : (runLabel?.apexMode ?? unlabelled);

  const [player, setPlayer] = useState(legendInitial.playerLegend ?? none);
  const [teammateOne, setTeammateOne] = useState(
    legendInitial.teammateLegends[0] ?? none,
  );
  const [teammateTwo, setTeammateTwo] = useState(
    legendInitial.teammateLegends[1] ?? none,
  );
  const [apexMap, setApexMap] = useState(initialMap);
  const [apexMode, setApexMode] = useState(initialMode);

  const legendOptions: SelectOption[] = (legends.data ?? []).map((legend) => ({
    value: legend,
    label: legend,
  }));
  const playerOptions = [
    { value: none, label: legendDetectionCopy.cantTell },
    ...legendOptions,
  ];
  const teammateOptions = [{ value: none, label: copy.none }, ...legendOptions];
  const mapOptions: SelectOption[] = [
    { value: unlabelled, label: copy.notLabelledOption },
    ...(maps.data ?? []).map((key) => ({
      value: key,
      label: formatApexMap(key) ?? key,
    })),
  ];
  const modeOptions: SelectOption[] = [
    { value: unlabelled, label: copy.notLabelledOption },
    ...(modes.data ?? []).map((key) => ({
      value: key,
      label: formatApexMode(key) ?? key,
    })),
  ];
  const verdict = labelVerdict(succeededRun ?? null, clip.label);
  const pending = setLabel.isPending || clearLabel.isPending;

  function save(
    playerLegend: string | null,
    teammateLegends: string[],
    nextMap: string | null,
    nextMode: string | null,
  ) {
    setLabel.mutate({
      clipId: clip.clipId,
      playerLegend,
      teammateLegends,
      apexMap: nextMap,
      apexMode: nextMode,
    });
  }

  return (
    <div className="rs-legend-label">
      <div className="rs-legend-result-heading">
        <h3 className="rs-eyebrow">{copy.heading}</h3>
        {verdict === "correct" ? (
          <Badge tone="accent">{copy.resultMatches}</Badge>
        ) : verdict === "wrong" ? (
          <Badge tone="danger">{copy.resultWrong}</Badge>
        ) : clip.label ? null : (
          <Badge>{copy.notLabelled}</Badge>
        )}
      </div>
      <div className="rs-legend-label-fields">
        <label>
          <span className="rs-meta">{copy.you}</span>
          <Select
            aria-label={copy.yourLegend}
            options={playerOptions}
            value={player}
            onValueChange={setPlayer}
          />
        </label>
        <label>
          <span className="rs-meta">{copy.teammate}</span>
          <Select
            aria-label={copy.firstTeammate}
            options={teammateOptions}
            value={teammateOne}
            onValueChange={setTeammateOne}
          />
        </label>
        <label>
          <span className="rs-meta">{copy.teammate}</span>
          <Select
            aria-label={copy.secondTeammate}
            options={teammateOptions}
            value={teammateTwo}
            onValueChange={setTeammateTwo}
          />
        </label>
        <label>
          <span className="rs-meta">{copy.map}</span>
          <Select
            aria-label={copy.clipMap}
            options={mapOptions}
            value={apexMap}
            onValueChange={setApexMap}
          />
        </label>
        <label>
          <span className="rs-meta">{copy.mode}</span>
          <Select
            aria-label={copy.clipMode}
            options={modeOptions}
            value={apexMode}
            onValueChange={setApexMode}
          />
        </label>
      </div>
      <div className="rs-legend-label-actions">
        {succeededRun ? (
          <Button
            size="sm"
            variant="primary"
            disabled={pending}
            onClick={() => {
              const detected = labelFromRun(succeededRun);
              save(
                detected.playerLegend,
                detected.teammateLegends,
                detected.apexMap ??
                  (clip.label?.apexMapLabelledAt
                    ? (clip.label.apexMap ?? null)
                    : null),
                detected.apexMode ??
                  (clip.label?.apexModeLabelledAt
                    ? (clip.label.apexMode ?? null)
                    : null),
              );
            }}
            title={copy.markCorrectTitle}
          >
            {copy.markCorrect}
          </Button>
        ) : null}
        <Button
          size="sm"
          disabled={
            pending || legends.isLoading || maps.isLoading || modes.isLoading
          }
          onClick={() =>
            save(
              player === none ? null : player,
              [teammateOne, teammateTwo].filter((legend) => legend !== none),
              apexMap === unlabelled ? null : apexMap,
              apexMode === unlabelled ? null : apexMode,
            )
          }
        >
          {copy.saveLabel}
        </Button>
        {clip.label ? (
          <Button
            size="sm"
            variant="ghost"
            disabled={pending}
            onClick={() => clearLabel.mutate(clip.clipId)}
          >
            {copy.clear}
          </Button>
        ) : null}
        {setLabel.isError ? (
          <span className="rs-legend-error">{setLabel.error.message}</span>
        ) : null}
      </div>
    </div>
  );
}
