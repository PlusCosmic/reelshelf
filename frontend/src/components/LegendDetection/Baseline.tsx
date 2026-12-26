import { useEffect, useState, type CSSProperties } from "react";
import { Link } from "@tanstack/react-router";
import { IconExternalLink } from "@tabler/icons-react";
import { Button, Input } from "@pluscosmic/ui";
import { formatDate } from "@/components/Reelshelf/reelshelf-model";
import { legendDetectionCopy } from "@/copy/legendDetection";
import {
  legendReferenceSheetUrl,
  type ApexField,
} from "@/shared/services/legendDetection";
import {
  formatApexMap,
  formatApexMode,
  formatConfidence,
} from "./legendReview";
import {
  lowConfidenceBelow,
  matchLegends,
  matchOptions,
  unknownKey,
  type BaselineTile,
} from "./legendBaseline";

const copy = legendDetectionCopy.baseline;

/**
 * A legend's portrait, cut out of the reference sheet the model is sent: its legends sit in name order, half on
 * each of two rows. A null legend shows a blank card.
 */
export function LegendPortrait({
  legend,
  legends,
  size = 40,
}: {
  legend: string | null;
  legends: string[];
  size?: number;
}) {
  const index = legend ? legends.indexOf(legend) : -1;
  if (index < 0)
    return (
      <span
        className="rs-baseline-portrait is-blank"
        style={{ width: size, height: size }}
        aria-hidden="true"
      >
        ?
      </span>
    );
  const columns = Math.ceil(legends.length / 2);
  const column = index % columns;
  const row = Math.floor(index / columns);
  const style: CSSProperties = {
    width: size,
    height: size,
    backgroundImage: `url(${legendReferenceSheetUrl})`,
    backgroundSize: `${columns * 100}% 200%`,
    backgroundPosition: `${(column / (columns - 1)) * 100}% ${row * 100}%`,
  };
  return (
    <span className="rs-baseline-portrait" style={style} aria-hidden="true" />
  );
}

/**
 * The bottom-left squad panel of a 16:9 frame, cut out in the browser with the same region the model's close-up
 * uses (see LegendHudCropper), so a whole group's portraits can be compared at a glance.
 */
export function HudCrop({
  src,
  className,
}: {
  src: string;
  className?: string;
}) {
  return (
    <span
      className={`rs-baseline-hud${className ? ` ${className}` : ""}`}
      style={{ backgroundImage: `url(${src})` }}
      aria-hidden="true"
    />
  );
}

export function answerLabel(
  answer: string | null,
  field: ApexField = "legend",
) {
  if (field === "map")
    return answer
      ? (formatApexMap(answer) ?? answer)
      : legendDetectionCopy.unknown;
  if (field === "mode")
    return answer
      ? (formatApexMode(answer) ?? answer)
      : legendDetectionCopy.unknown;
  return answer ?? legendDetectionCopy.cantTell;
}

/** One clip in a group. Hovering steps through its frames, in case the first shows a spectated teammate or menu. */
export function BaselineTileButton({
  tile,
  field = "legend",
  selected,
  onSelect,
}: {
  tile: BaselineTile;
  field?: ApexField;
  selected: boolean;
  onSelect: () => void;
}) {
  const frames = tile.clip.frameUrls;
  const [frame, setFrame] = useState(0);
  const [hovering, setHovering] = useState(false);
  useEffect(() => {
    if (!hovering || frames.length < 2) return;
    const timer = window.setInterval(
      () => setFrame((current) => (current + 1) % frames.length),
      650,
    );
    return () => window.clearInterval(timer);
  }, [hovering, frames.length]);

  const low = tile.confidence !== null && tile.confidence < lowConfidenceBelow;
  const classes = [
    "rs-baseline-tile",
    selected && "selected",
    tile.moved && "moved",
    tile.confirmed && !tile.moved && "confirmed",
  ]
    .filter(Boolean)
    .join(" ");
  const src = frames[hovering ? frame : 0];
  const labelText = answerLabel(tile.answer, field);
  return (
    <button
      type="button"
      className={classes}
      data-baseline-clip={tile.clip.clipId}
      aria-current={selected ? "true" : undefined}
      aria-label={copy.tile.label(tile.clip.title, labelText)}
      onClick={onSelect}
      onMouseEnter={() => setHovering(true)}
      onMouseLeave={() => {
        setHovering(false);
        setFrame(0);
      }}
    >
      {frames.length > 0 ? (
        field === "legend" ? (
          <HudCrop src={src} />
        ) : (
          <img
            className="rs-baseline-frame-tile"
            src={src}
            alt=""
            loading="lazy"
          />
        )
      ) : (
        <span
          className={
            field === "legend"
              ? "rs-baseline-hud is-missing"
              : "rs-baseline-frame-tile is-missing"
          }
        />
      )}
      <span className="rs-baseline-tile-meta">
        <span className="rs-baseline-tile-answer">
          {tile.moved ? "→ " : ""}
          {labelText}
        </span>
        <span className={`rs-baseline-tile-confidence${low ? " low" : ""}`}>
          {tile.confirmed
            ? "✓"
            : tile.confidence !== null
              ? formatConfidence(tile.confidence)
              : tile.source === "none"
                ? copy.tile.noResult
                : ""}
        </span>
      </span>
    </button>
  );
}

/** Picks a legend by typing a few letters: Enter takes the first match, Escape gives up. */
export function LegendPicker({
  legends,
  onPick,
  onCancel,
}: {
  legends: string[];
  onPick: (legend: string | null) => void;
  onCancel: () => void;
}) {
  const [query, setQuery] = useState("");
  const matches = matchLegends(legends, query);
  return (
    <div className="rs-baseline-picker">
      <label className="rs-baseline-picker-label">
        <span className="rs-meta">{copy.picker.hint}</span>
        <Input
          autoFocus
          value={query}
          placeholder={copy.picker.placeholder}
          aria-label={copy.picker.label}
          onChange={(event) => setQuery(event.target.value)}
          onKeyDown={(event) => {
            if (event.key === "Escape") {
              event.preventDefault();
              onCancel();
            } else if (event.key === "Enter") {
              event.preventDefault();
              if (matches.length > 0) onPick(matches[0]);
            }
          }}
        />
      </label>
      <div className="rs-baseline-picker-options">
        {matches.map((legend, index) => (
          <button
            key={legend}
            type="button"
            className={`rs-baseline-picker-option${index === 0 && query ? " first" : ""}`}
            onClick={() => onPick(legend)}
          >
            <LegendPortrait legend={legend} legends={legends} size={28} />
            {legend}
          </button>
        ))}
        <button
          type="button"
          className="rs-baseline-picker-option"
          onClick={() => onPick(null)}
        >
          <LegendPortrait legend={null} legends={legends} size={28} />
          {legendDetectionCopy.cantTell}
        </button>
      </div>
    </div>
  );
}

/** Picks a map or mode by typing a few letters: Enter takes the first match, Escape gives up. */
export function ContextPicker({
  field,
  options,
  onPick,
  onCancel,
}: {
  field: "map" | "mode";
  options: string[];
  onPick: (value: string) => void;
  onCancel: () => void;
}) {
  const [query, setQuery] = useState("");
  const format = (key: string) => answerLabel(key, field);
  const matches = matchOptions(options, query, format);
  return (
    <div className="rs-baseline-picker">
      <label className="rs-baseline-picker-label">
        <span className="rs-meta">{copy.picker.hint}</span>
        <Input
          autoFocus
          value={query}
          placeholder={
            field === "map"
              ? copy.picker.mapPlaceholder
              : copy.picker.modePlaceholder
          }
          aria-label={
            field === "map" ? copy.picker.mapLabel : copy.picker.modeLabel
          }
          onChange={(event) => setQuery(event.target.value)}
          onKeyDown={(event) => {
            if (event.key === "Escape") {
              event.preventDefault();
              onCancel();
            } else if (event.key === "Enter") {
              event.preventDefault();
              if (matches.length > 0) onPick(matches[0]);
            }
          }}
        />
      </label>
      <div className="rs-baseline-picker-options">
        {matches.map((option, index) => (
          <button
            key={option}
            type="button"
            className={`rs-baseline-picker-option${index === 0 && query ? " first" : ""}`}
            onClick={() => onPick(option)}
          >
            {format(option)}
          </button>
        ))}
      </div>
    </div>
  );
}

/** The selected clip: its close-up (for legends) and full frame, every frame to step through, and its answer to change. */
export function BaselinePanel({
  tile,
  field = "legend",
  legends,
  options = [],
  frame,
  onFrame,
  picking,
  onStartPicking,
  onPick,
  onCancelPicking,
}: {
  tile: BaselineTile;
  field?: ApexField;
  legends: string[];
  options?: string[];
  frame: number;
  onFrame: (frame: number) => void;
  picking: boolean;
  onStartPicking: () => void;
  onPick: (value: string | null) => void;
  onCancelPicking: () => void;
}) {
  const { clip } = tile;
  const src = clip.frameUrls[frame] ?? clip.frameUrls[0];
  const savedDate =
    field === "map"
      ? clip.mapLabel?.labelledAt
      : field === "mode"
        ? clip.modeLabel?.labelledAt
        : clip.label?.labelledAt;
  const source =
    tile.source === "label" && savedDate
      ? copy.panel.labelled(formatDate(savedDate))
      : tile.source === "result" && clip.result
        ? copy.panel.currentResult(
            clip.result.model,
            tile.confidence !== null ? formatConfidence(tile.confidence) : null,
            field === "legend" && clip.result.hudDetected === false,
          )
        : field === "legend"
          ? copy.panel.noResult
          : copy.panel.noContextResult(field);
  return (
    <aside className="rs-baseline-panel" aria-label={copy.panel.label}>
      <div className="rs-baseline-panel-heading">
        <div>
          <strong>{clip.title}</strong>
          <div className="rs-meta">
            {clip.ownerName} · {formatDate(clip.createdAt)}
          </div>
        </div>
        <Link
          to="/legend-detection"
          search={{ clip: clip.clipId }}
          className="rs-legend-open-clip"
          aria-label={copy.panel.openInReview}
          title={copy.panel.openInReview}
        >
          <IconExternalLink size={16} />
        </Link>
      </div>
      {src ? (
        <>
          {field === "legend" ? <HudCrop src={src} className="large" /> : null}
          <img className="rs-baseline-panel-frame" src={src} alt="" />
        </>
      ) : null}
      <div className="rs-baseline-frames">
        {clip.frameUrls.map((url, index) => (
          <button
            key={url}
            type="button"
            className={`rs-baseline-frame${index === frame ? " selected" : ""}`}
            aria-label={copy.panel.frame(index + 1)}
            aria-pressed={index === frame}
            onClick={() => onFrame(index)}
          >
            <img src={url} alt="" loading="lazy" />
            <span>{index + 1}</span>
          </button>
        ))}
      </div>
      <div className="rs-baseline-answer">
        {field === "legend" ? (
          <LegendPortrait legend={tile.answer} legends={legends} size={48} />
        ) : null}
        <div>
          <div className="rs-eyebrow">{copy.panel.answer}</div>
          <div className="rs-baseline-answer-name">
            {answerLabel(tile.answer, field)}
          </div>
          <div className="rs-meta">{source}</div>
        </div>
      </div>
      {picking ? (
        field === "legend" ? (
          <LegendPicker
            legends={legends}
            onPick={onPick}
            onCancel={onCancelPicking}
          />
        ) : (
          <ContextPicker
            field={field}
            options={options}
            onPick={onPick}
            onCancel={onCancelPicking}
          />
        )
      ) : (
        <div className="rs-baseline-actions">
          <Button onClick={onStartPicking}>
            {field === "map"
              ? copy.panel.changeMap
              : field === "mode"
                ? copy.panel.changeMode
                : copy.panel.changeLegend}
          </Button>
          <Button
            onClick={() => onPick(field === "legend" ? null : unknownKey)}
          >
            {field === "legend" ? copy.panel.cantTell : copy.panel.unknown}
          </Button>
        </div>
      )}
      <p className="rs-meta rs-baseline-panel-note">{copy.panel.note}</p>
    </aside>
  );
}
