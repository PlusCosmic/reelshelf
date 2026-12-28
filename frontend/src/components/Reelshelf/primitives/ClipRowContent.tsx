import type { CSSProperties } from "react";
import { IconPlayerPlayFilled } from "@tabler/icons-react";
import type { Clip, GameCategoryResponse } from "@/api-client";
import {
  clipStageLabel,
  type ClipStage,
} from "@/components/AddClips/addClipsModel";
import { libraryCopy } from "@/copy/library";
import {
  bookBinding,
  formatDuration,
  legendPortraitUrl,
  thumbnailUrl,
} from "../reelshelf-model";
import { StitchedDot } from "../StitchedDot";
import { SharedIndicator } from "./SharedIndicator";

export function ClipThumb({
  clip,
  category,
  compact = false,
  onClick,
  stage,
}: {
  clip: Clip;
  category?: GameCategoryResponse | null;
  compact?: boolean;
  onClick?: () => void;
  /** A clip still on its way in: shown dimmed with its progress along the bottom. */
  stage?: ClipStage;
}) {
  const arriving =
    stage && (stage.kind === "uploading" || stage.kind === "processing");
  const firstTag = clip.tags[0];
  const Tag = onClick ? "button" : "span";
  return (
    <Tag
      {...(onClick ? { type: "button" as const } : {})}
      className={`rs-thumb${arriving ? " arriving" : ""}`}
      onClick={onClick}
      // The game's cloth shows while the thumbnail loads, or instead of one that's missing.
      style={
        category
          ? ({ background: bookBinding(category).cloth } as CSSProperties)
          : undefined
      }
      aria-label={onClick ? libraryCopy.clip.open(clip.video.title) : undefined}
    >
      {thumbnailUrl(clip) ? (
        <img
          // Keyed by URL: a thumbnail that arrives after the clip was first listed gets a fresh element,
          // not one an earlier failure hid.
          key={thumbnailUrl(clip)}
          src={thumbnailUrl(clip)!}
          alt=""
          loading="lazy"
          onError={(event) => {
            event.currentTarget.style.display = "none";
          }}
        />
      ) : null}
      <div className="rs-play-reticle">
        <span>
          <IconPlayerPlayFilled size={14} />
        </span>
      </div>
      {!compact && firstTag ? (
        <span className="rs-tag-badge">{firstTag}</span>
      ) : null}
      {compact && clip.share.shared ? <SharedIndicator compact /> : null}
      {clip.video.durationSeconds > 0 ? (
        <span className="rs-duration">
          {formatDuration(clip.video.durationSeconds)}
        </span>
      ) : null}
      {arriving ? (
        <span className={`rs-thumb-progress ${stage.kind}`} aria-hidden="true">
          <span style={{ width: `${stage.progress ?? 0}%` }} />
        </span>
      ) : null}
    </Tag>
  );
}

/**
 * An Apex legend's portrait as a small 2:1 plate, underlined in the game's cloth. The legend's name always goes
 * beside it, so the picture itself is decoration.
 */
export function LegendPlate({
  legend,
  cloth,
  size = "medium",
}: {
  legend: string;
  cloth?: string;
  size?: "small" | "medium" | "large" | "tile";
}) {
  return (
    <span
      className={`rs-legend-plate ${size}`}
      style={cloth ? ({ "--cloth": cloth } as CSSProperties) : undefined}
      aria-hidden="true"
    >
      <img
        src={legendPortraitUrl(legend)}
        alt=""
        loading="lazy"
        onError={(event) => {
          event.currentTarget.style.display = "none";
        }}
      />
    </span>
  );
}

/**
 * What a filmstrip row shows of a clip, inside whatever the row is: a link in the library, plain in the landing page's
 * example.
 */
export function ClipRowContent({
  clip,
  category,
  showGame,
  showLegend = false,
  current = false,
  stage,
}: {
  clip: Clip;
  category: GameCategoryResponse | undefined;
  showGame: boolean;
  /** The legend column, kept even for a clip whose legend isn't known so the columns line up. */
  showLegend?: boolean;
  current?: boolean;
  stage: ClipStage;
}) {
  const cloth = category ? bookBinding(category).cloth : undefined;
  const legend = showLegend ? clip.legend : null;
  return (
    <>
      <ClipThumb clip={clip} category={category} compact stage={stage} />
      <span className="rs-row-body">
        {current ? (
          <span className="rs-row-now">{libraryCopy.clip.nowPlaying}</span>
        ) : null}
        <span className="rs-row-heading">
          <strong className="rs-row-title">{clip.video.title}</strong>
          {!clip.isViewed ? (
            <>
              <StitchedDot className="rs-row-new" />
              <span className="rs-visually-hidden">
                {libraryCopy.clip.notWatched}
              </span>
            </>
          ) : null}
        </span>
        {stage.kind !== "ready" ? (
          <span className={`rs-row-stage ${stage.kind}`}>
            {clipStageLabel(stage)}
          </span>
        ) : null}
        <span className="rs-meta">
          {/* Where there's no room for the legend column (beside the player, or on a phone), the legend
            leads the meta line instead. */}
          {legend ? (
            <span className="rs-row-legend-inline">
              <LegendPlate legend={legend} cloth={cloth} size="small" />
              {legend}
            </span>
          ) : null}
          {clip.tags
            .slice(0, 3)
            .map((tag) => `#${tag}`)
            .join(" ")}
          {clip.share.shared ? (
            <span className="rs-row-shared">
              <SharedIndicator />
            </span>
          ) : null}
        </span>
      </span>
      {showGame ? (
        <span className="wide-only rs-row-game">
          {category?.coverUrl ? (
            <img src={category.coverUrl} alt="" loading="lazy" />
          ) : null}
          {category?.name ?? libraryCopy.clip.game}
        </span>
      ) : null}
      {showLegend ? (
        <span className="wide-only rs-row-legend">
          {legend ? (
            <>
              <LegendPlate legend={legend} cloth={cloth} />
              <span className="rs-visually-hidden">
                {libraryCopy.clip.playedAs}
              </span>
              {legend}
            </>
          ) : null}
        </span>
      ) : null}
      <span className="wide-only rs-meta rs-row-duration">
        {formatDuration(clip.video.durationSeconds)}
      </span>
    </>
  );
}
