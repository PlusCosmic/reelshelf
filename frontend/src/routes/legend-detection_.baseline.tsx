import { createFileRoute, Link, useNavigate } from "@tanstack/react-router";
import { useEffect, useMemo, useRef, useState } from "react";
import { Button, Checkbox, Chip } from "@pluscosmic/ui";
import {
  answerLabel,
  BaselinePanel,
  BaselineTileButton,
  LegendPortrait,
} from "@/components/LegendDetection/Baseline";
import {
  buildGroups,
  cantTellKey,
  confirmContextLabels,
  confirmLabels,
  groupKeyOf,
  isConfirmedForField,
  lowConfidenceBelow,
  noResultKey,
  unknownKey,
  type BaselineGroup,
} from "@/components/LegendDetection/legendBaseline";
import { formatConfidence } from "@/components/LegendDetection/legendReview";
import { commonCopy } from "@/copy/common";
import { legendDetectionCopy } from "@/copy/legendDetection";
import { runsCopy } from "@/copy/runs";
import {
  useApexMaps,
  useApexModes,
  useChangeBaselineLabels,
  useCurrentUser,
  useLegendBaseline,
  useLegendNames,
  type BaselineLabelChange,
} from "@/hooks/queries";
import type { ApexField } from "@/shared/services/legendDetection";

const copy = legendDetectionCopy.baseline;
const apexFields: readonly ApexField[] = ["legend", "map", "mode"];

type LegendBaselineSearch = { field?: ApexField };

export const Route = createFileRoute("/legend-detection_/baseline")({
  component: LegendBaselineRoute,
  validateSearch: (search: Record<string, unknown>): LegendBaselineSearch => ({
    field:
      search.field === "legend" ||
      search.field === "map" ||
      search.field === "mode"
        ? search.field
        : undefined,
  }),
});

function LegendBaselineRoute() {
  const { data: user, isLoading } = useCurrentUser();

  if (isLoading)
    return <div className="rs-section rs-empty">{commonCopy.loading}</div>;
  if (!user?.isAdmin)
    return <div className="rs-section rs-empty">{copy.adminsOnly}</div>;
  return <LegendBaseline />;
}

/** One step the page can take back: the change that reverses it, and where moved clips sat before it. */
type UndoStep = {
  inverse: BaselineLabelChange;
  origins: Map<string, string>;
};

function groupTitle(group: BaselineGroup, field: ApexField) {
  if (group.key === noResultKey) return copy.noResultGroup;
  if (group.key === cantTellKey) return legendDetectionCopy.cantTell;
  return answerLabel(group.key, field);
}

function LegendBaseline() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const field: ApexField = search.field ?? "legend";
  const baseline = useLegendBaseline();
  const names = useLegendNames();
  const maps = useApexMaps();
  const modes = useApexModes();
  const legends = useMemo(() => names.data ?? [], [names.data]);
  const fieldOptions = useMemo(
    () => (field === "map" ? (maps.data ?? []) : (modes.data ?? [])),
    [field, maps.data, modes.data],
  );
  const change = useChangeBaselineLabels();
  const mutateLabels = change.mutate;
  const clips = useMemo(() => baseline.data ?? [], [baseline.data]);

  const [showConfirmed, setShowConfirmed] = useState(false);
  // Clips relabelled during this visit stay in the group they were found in, keyed by clip id.
  const [origins, setOrigins] = useState<Map<string, string>>(new Map());
  const [undo, setUndo] = useState<UndoStep[]>([]);
  const [selectedId, setSelectedId] = useState<string>();
  const [frame, setFrame] = useState(0);
  const [picking, setPicking] = useState(false);

  const groups = useMemo(
    () => buildGroups(clips, origins, showConfirmed, field),
    [clips, origins, showConfirmed, field],
  );
  const tiles = useMemo(() => groups.flatMap((group) => group.tiles), [groups]);
  const selected =
    tiles.find((tile) => tile.clip.clipId === selectedId) ?? tiles[0];
  const selectedGroup = groups.find((group) =>
    group.tiles.some((tile) => tile === selected),
  );
  const confirmed = clips.filter((clip) =>
    isConfirmedForField(clip, field),
  ).length;

  function switchField(nextField: ApexField) {
    if (nextField === field) return;
    setOrigins(new Map());
    setUndo([]);
    setSelectedId(undefined);
    setFrame(0);
    setPicking(false);
    void navigate({
      search: nextField === "legend" ? {} : { field: nextField },
      replace: true,
    });
  }

  function select(clipId: string | undefined) {
    setSelectedId(clipId);
    setFrame(0);
    setPicking(false);
  }

  function apply(
    set: BaselineLabelChange,
    inverse: BaselineLabelChange,
    nextOrigins = origins,
  ) {
    mutateLabels(set);
    setUndo((steps) => [...steps.slice(-49), { inverse, origins }]);
    setOrigins(nextOrigins);
  }

  /** Labels the selected clip and moves on to the next one in the list. */
  function relabel(value: string | null) {
    if (!selected) return;
    const { clip } = selected;
    const group =
      selectedGroup?.key ?? groupKeyOf(selected.answer, selected.source, field);
    const nextOrigins = new Map(origins);
    if (!nextOrigins.has(clip.clipId)) nextOrigins.set(clip.clipId, group);
    const index = tiles.indexOf(selected);

    if (field === "legend") {
      apply(
        {
          field: "legend",
          set: [{ clipId: clip.clipId, playerLegend: value }],
          clear: [],
        },
        clip.label
          ? {
              field: "legend",
              set: [
                { clipId: clip.clipId, playerLegend: clip.label.playerLegend },
              ],
              clear: [],
            }
          : { field: "legend", set: [], clear: [clip.clipId] },
        nextOrigins,
      );
    } else {
      const nextValue = value ?? unknownKey;
      const previous = field === "map" ? clip.mapLabel : clip.modeLabel;
      apply(
        { field, set: [{ clipId: clip.clipId, value: nextValue }], clear: [] },
        previous
          ? {
              field,
              set: [{ clipId: clip.clipId, value: previous.value }],
              clear: [],
            }
          : { field, set: [], clear: [clip.clipId] },
        nextOrigins,
      );
    }
    select(tiles[index + 1]?.clip.clipId ?? clip.clipId);
  }

  /** Saves every unconfirmed clip in the group as shown, then jumps to the next group with work left. */
  function confirmGroup(group: BaselineGroup | undefined) {
    if (!group || group.pending.length === 0) return;
    if (field === "legend") {
      const labels = confirmLabels(group);
      apply(
        { field: "legend", set: labels, clear: [] },
        {
          field: "legend",
          set: [],
          clear: labels.map((label) => label.clipId),
        },
      );
    } else {
      const labels = confirmContextLabels(group);
      apply(
        { field, set: labels, clear: [] },
        { field, set: [], clear: labels.map((label) => label.clipId) },
      );
    }
    const next = groups.find(
      (other) => other !== group && other.pending.length > 0,
    );
    select(next?.tiles[0]?.clip.clipId);
  }

  function undoLast() {
    const step = undo[undo.length - 1];
    if (!step) return;
    mutateLabels(step.inverse);
    setOrigins(step.origins);
    setUndo((steps) => steps.slice(0, -1));
  }

  function moveGroup(delta: number) {
    const index = groups.findIndex((group) => group === selectedGroup);
    const next =
      groups[Math.max(0, Math.min(groups.length - 1, index + delta))];
    if (next?.tiles[0]) select(next.tiles[0].clip.clipId);
  }

  // The keys mirror the review page's j / k, with Enter to pick a legend, x for can't tell, c to confirm the
  // selected clip's group and u to undo. They are ignored while typing, so the picker keeps its own keys.
  const keys = useRef<(event: KeyboardEvent) => void>(() => {});
  keys.current = (event: KeyboardEvent) => {
    if (event.metaKey || event.ctrlKey || event.altKey) return;
    if (
      event.target instanceof HTMLElement &&
      event.target.closest("input, textarea, select, [contenteditable]")
    )
      return;
    const index = selected ? tiles.indexOf(selected) : -1;
    const handled = () => event.preventDefault();
    switch (event.key) {
      case "j":
      case "ArrowRight":
        handled();
        select(tiles[Math.min(tiles.length - 1, index + 1)]?.clip.clipId);
        break;
      case "k":
      case "ArrowLeft":
        handled();
        select(tiles[Math.max(0, index - 1)]?.clip.clipId);
        break;
      case "ArrowDown":
        handled();
        moveGroup(1);
        break;
      case "ArrowUp":
        handled();
        moveGroup(-1);
        break;
      case "Enter":
      case "/":
        // Enter on a clip's tile picks its legend; on any other button it presses the button.
        if (
          !selected ||
          (event.target instanceof HTMLButtonElement &&
            !event.target.dataset.baselineClip)
        )
          return;
        handled();
        setPicking(true);
        break;
      case "x":
        handled();
        relabel(field === "legend" ? null : unknownKey);
        break;
      case "c":
        handled();
        confirmGroup(selectedGroup);
        break;
      case "u":
        handled();
        undoLast();
        break;
      case "Escape":
        setPicking(false);
        break;
      default:
        if (/^[1-6]$/.test(event.key) && selected) {
          const next = Number(event.key) - 1;
          if (next < selected.clip.frameUrls.length) setFrame(next);
        }
    }
  };
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => keys.current(event);
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, []);

  const scrollId = selected?.clip.clipId;
  useEffect(() => {
    if (!scrollId) return;
    document
      .querySelector(`[data-baseline-clip="${scrollId}"]`)
      ?.scrollIntoView({ block: "nearest" });
  }, [scrollId]);

  return (
    <div className="rs-legend-page">
      <header className="rs-legend-header">
        <div>
          <div className="rs-eyebrow">{copy.eyebrow}</div>
          <h1 className="rs-display rs-h2">{copy.titleFor(field)}</h1>
          <p className="rs-meta rs-baseline-intro">{copy.intro}</p>
        </div>
        <div className="rs-baseline-progress">
          <div className="rs-baseline-progress-text">
            {copy.progress(<strong>{confirmed}</strong>, clips.length)}
          </div>
          <div
            className="rs-baseline-progress-track"
            role="progressbar"
            aria-label={copy.progressLabel}
            aria-valuemin={0}
            aria-valuemax={clips.length}
            aria-valuenow={confirmed}
          >
            <span
              style={{
                width: `${clips.length ? (confirmed / clips.length) * 100 : 0}%`,
              }}
            />
          </div>
          <Link to="/legend-detection" className="rs-meta">
            {legendDetectionCopy.backToReview}
          </Link>
        </div>
      </header>

      <div className="rs-baseline-toolbar">
        <div
          className="rs-chip-row rs-field-switch"
          role="group"
          aria-label={copy.fieldLabel}
        >
          {apexFields.map((item) => (
            <Chip
              key={item}
              active={field === item}
              onClick={() => switchField(item)}
            >
              {legendDetectionCopy.fields[item]}
            </Chip>
          ))}
        </div>
        <label className="rs-baseline-toggle">
          <Checkbox
            checked={showConfirmed}
            onChange={(event) => setShowConfirmed(event.target.checked)}
          />
          {copy.showConfirmed}
        </label>
        <Button size="sm" onClick={undoLast} disabled={undo.length === 0}>
          {copy.undo}
        </Button>
        {change.isError ? (
          <span className="rs-legend-error">
            {copy.savingFailed(change.error.message)}
          </span>
        ) : null}
        <span className="rs-meta rs-baseline-keys">
          {field === "legend" ? copy.keys : copy.contextKeys}
        </span>
      </div>

      {baseline.isLoading ? (
        <div className="rs-empty">{runsCopy.loadingClips}</div>
      ) : baseline.isError ? (
        <div className="rs-empty">{runsCopy.clipsNotLoaded}</div>
      ) : clips.length === 0 ? (
        <div className="rs-empty">{legendDetectionCopy.noApexClips}</div>
      ) : (
        <div className="rs-baseline-layout">
          <div className="rs-baseline-groups">
            {groups.length === 0 ? (
              <div className="rs-empty">{copy.allConfirmed}</div>
            ) : null}
            {groups.map((group) => (
              <section
                key={group.key}
                className={`rs-baseline-group${group === selectedGroup ? " current" : ""}`}
                aria-label={groupTitle(group, field)}
              >
                <header className="rs-baseline-group-heading">
                  {field === "legend" ? (
                    <LegendPortrait
                      legend={group.legend}
                      legends={legends}
                      size={44}
                    />
                  ) : null}
                  <div className="rs-baseline-group-title">
                    <h2>{groupTitle(group, field)}</h2>
                    <div className="rs-meta">
                      {copy.groupSummary({
                        total: group.total,
                        done: group.done,
                        pending: group.pending.length,
                        lowestConfidence:
                          group.lowestConfidence !== null
                            ? formatConfidence(group.lowestConfidence)
                            : null,
                        moved: group.movedCount,
                      })}
                    </div>
                  </div>
                  {group.pending.length > 0 ? (
                    <Button
                      variant="primary"
                      onClick={() => confirmGroup(group)}
                    >
                      {copy.confirm(
                        group.pending.length,
                        group.key === noResultKey,
                        field === "legend"
                          ? legendDetectionCopy.cantTell
                          : legendDetectionCopy.unknown,
                      )}
                    </Button>
                  ) : null}
                </header>
                {group.tiles.length > 0 ? (
                  <div className="rs-baseline-tiles">
                    {group.tiles.map((tile) => (
                      <BaselineTileButton
                        key={tile.clip.clipId}
                        tile={tile}
                        field={field}
                        selected={tile === selected}
                        onSelect={() => select(tile.clip.clipId)}
                      />
                    ))}
                  </div>
                ) : null}
              </section>
            ))}
          </div>
          {selected ? (
            <BaselinePanel
              key={`${field}/${selected.clip.clipId}`}
              tile={selected}
              field={field}
              legends={legends}
              options={fieldOptions}
              frame={frame}
              onFrame={setFrame}
              picking={picking}
              onStartPicking={() => setPicking(true)}
              onPick={relabel}
              onCancelPicking={() => setPicking(false)}
            />
          ) : null}
        </div>
      )}
      <p className="rs-meta rs-baseline-footnote">
        {field === "legend"
          ? copy.footnote(
              formatConfidence(lowConfidenceBelow),
              answerLabel(null),
            )
          : copy.contextFootnote(formatConfidence(lowConfidenceBelow), field)}
      </p>
    </div>
  );
}
