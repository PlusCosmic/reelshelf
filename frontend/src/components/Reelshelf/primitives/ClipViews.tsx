import { Link } from "@tanstack/react-router";
import type { MouseEvent, PointerEvent } from "react";
import { useEffect, useRef } from "react";
import { IconCheck } from "@tabler/icons-react";
import type { Clip, GameCategoryResponse } from "@/api-client";
import { clipStageFor } from "@/components/AddClips/addClipsModel";
import { useUploadForClip } from "@/components/AddClips/UploadsProvider";
import { binCopy } from "@/copy/bin";
import { libraryCopy } from "@/copy/library";
import { categoryForClip, formatDate } from "../reelshelf-model";
import { isChosen, type ClipSelection } from "../clipSelection";
import type { ClipListSearch } from "../libraryList";
import { ClipRowContent, ClipThumb } from "./ClipRowContent";
import { FilmstripHeadingLine, headingShowsYear } from "./FilmstripHeadingLine";
import { filmstripItems, type FilmstripGrouping } from "./filmstripItems";
import { SharedIndicator } from "./SharedIndicator";

function ClipCard({
  clip,
  categories,
  compact = false,
}: {
  clip: Clip;
  categories: GameCategoryResponse[];
  compact?: boolean;
}) {
  const category = categoryForClip(clip, categories);
  return (
    <article className="rs-card">
      <Link
        to="/games/$slug/$clipId"
        params={{ slug: clip.categorySlug, clipId: clip.clipId }}
      >
        <ClipThumb clip={clip} category={category} compact={compact} />
      </Link>
      <Link
        to="/games/$slug/$clipId"
        params={{ slug: clip.categorySlug, clipId: clip.clipId }}
      >
        <h3 className="rs-card-title">{clip.video.title}</h3>
      </Link>
      <div className="rs-meta">
        <span>
          {category?.name ??
            clip.categorySlug ??
            libraryCopy.clip.uncategorised}
        </span>
        <span className="rs-dot" />
        <span>{formatDate(clip.createdAt)}</span>
        {!clip.isViewed ? (
          <>
            <span className="rs-dot" />
            <span>{libraryCopy.clip.new}</span>
          </>
        ) : null}
        {clip.share.shared ? (
          <>
            <span className="rs-dot" />
            <SharedIndicator />
          </>
        ) : null}
      </div>
    </article>
  );
}

/**
 * Choosing clips in a filmstrip: the list's selection, and what toggling a row, a run of rows or a heading does to it.
 * Dragging from one row's check over others sets them all the way the first went.
 */
export type ClipListChoosing = {
  selection: ClipSelection;
  onToggle: (clipId: string, range: boolean) => void;
  onSet: (clipIds: string[], selected: boolean) => void;
};

/** A drag across the rows' checks, choosing (or clearing) each row it passes. */
type Paint = { selected: boolean } | null;

function ClipRow({
  clip,
  category,
  showGame,
  showLegend,
  current,
  search,
  choosing,
  paint,
  fromList,
}: {
  clip: Clip;
  category: GameCategoryResponse | undefined;
  showGame: boolean;
  /** The legend column, kept even for a clip whose legend isn't known so the columns line up. */
  showLegend: boolean;
  current: boolean;
  search: ClipListSearch | undefined;
  choosing?: ClipListChoosing;
  paint?: { current: Paint };
  fromList?: boolean;
}) {
  const stage = clipStageFor(clip, useUploadForClip(clip.clipId));
  const row = (
    <Link
      className={`rs-row${showGame ? "" : " no-game"}${showLegend ? " has-legend" : ""}${current ? " current" : ""}`}
      to="/games/$slug/$clipId"
      params={{ slug: clip.categorySlug, clipId: clip.clipId }}
      search={search}
      // Back from the clip returns to this list where it was, rather than opening it afresh at the top.
      state={fromList ? { fromList: true } : undefined}
      aria-current={current ? "page" : undefined}
      onClick={
        choosing?.selection.active
          ? (event: MouseEvent) => {
              // While choosing, a row toggles; a modified click still opens the clip in a new tab.
              if (event.metaKey || event.ctrlKey || event.button !== 0) return;
              event.preventDefault();
              choosing.onToggle(clip.clipId, event.shiftKey);
            }
          : undefined
      }
    >
      <ClipRowContent
        clip={clip}
        category={category}
        showGame={showGame}
        showLegend={showLegend}
        current={current}
        stage={stage}
      />
    </Link>
  );
  if (!choosing) return row;

  const chosen = isChosen(choosing.selection, clip.clipId);
  return (
    <div
      className={`rs-row-select${chosen ? " chosen" : ""}${choosing.selection.active ? " choosing" : ""}`}
      data-clip-id={clip.clipId}
      onPointerEnter={(event: PointerEvent) => {
        if (paint?.current && event.buttons === 1)
          choosing.onSet([clip.clipId], paint.current.selected);
      }}
    >
      <button
        type="button"
        role="checkbox"
        aria-checked={chosen}
        className="rs-row-check"
        aria-label={binCopy.selection.toggle(clip.video.title)}
        onPointerDown={(event: PointerEvent) => {
          if (event.button !== 0 || event.shiftKey || !paint) return;
          // Pressing starts a drag; the press itself toggles this row.
          paint.current = { selected: !chosen };
          choosing.onSet([clip.clipId], !chosen);
        }}
        onClick={(event: MouseEvent) => {
          // The pointer already toggled it on press; keys and shift-clicks come through here.
          if (event.shiftKey) choosing.onToggle(clip.clipId, true);
          else if (event.detail === 0) choosing.onToggle(clip.clipId, false);
        }}
      >
        <IconCheck size={14} aria-hidden="true" />
      </button>
      {row}
    </div>
  );
}

export function ClipGrid({
  clips,
  categories,
  variant = "poster",
  groupBy,
  hasMore = false,
  showGame = true,
  currentClipId,
  linkSearch,
  choosing,
  fromList,
}: {
  clips: Clip[];
  categories: GameCategoryResponse[];
  variant?: "poster" | "grid" | "filmstrip";
  /** Filmstrip only: a heading before each month's or night's clips, for lists in date order. */
  groupBy?: FilmstripGrouping;
  /** Filmstrip only: there are clips still to load, so the last night's count isn't known yet. */
  hasMore?: boolean;
  /** Filmstrip only: the game column, which a single game's list does not need. */
  showGame?: boolean;
  /** Filmstrip only: the clip being watched, marked in the list. */
  currentClipId?: string;
  /** Filmstrip only: carried on each clip's link, such as the library list it was opened from. */
  linkSearch?: ClipListSearch;
  /** Filmstrip only: rows can be chosen, to bin together. */
  choosing?: ClipListChoosing;
  /** Filmstrip only: this is a library list, which a clip opened from it goes back to. */
  fromList?: boolean;
}) {
  const paint = useRef<Paint>(null);
  useEffect(() => {
    if (!choosing) return;
    const end = () => {
      paint.current = null;
    };
    window.addEventListener("pointerup", end);
    window.addEventListener("pointercancel", end);
    return () => {
      window.removeEventListener("pointerup", end);
      window.removeEventListener("pointercancel", end);
    };
  }, [choosing]);

  if (clips.length === 0) {
    return <div className="rs-empty">{libraryCopy.list.empty}</div>;
  }

  if (variant === "filmstrip") {
    // The legend is only shown in one game's list (the Apex book, or more from it beside the player), never
    // beside the game column of a mixed list.
    const showLegend = !showGame && clips.some((clip) => clip.legend);
    const items = filmstripItems(clips, groupBy);
    const lastHeading = items.findLast((item) => item.kind === "heading");
    return (
      <div className="rs-filmstrip">
        {items.map((item) =>
          item.kind === "heading" ? (
            <FilmstripHeadingLine
              key={item.key}
              heading={item}
              counted={!(hasMore && item === lastHeading)}
            >
              {choosing ? (
                <HeadingCheck
                  label={binCopy.selection.group(
                    headingShowsYear(item)
                      ? `${item.title} ${item.year}`
                      : item.title,
                  )}
                  clipIds={item.clipIds}
                  choosing={choosing}
                />
              ) : null}
            </FilmstripHeadingLine>
          ) : (
            <ClipRow
              key={item.clip.clipId}
              clip={item.clip}
              category={categoryForClip(item.clip, categories)}
              showGame={showGame}
              showLegend={showLegend}
              current={item.clip.clipId === currentClipId}
              search={linkSearch}
              choosing={choosing}
              paint={paint}
              fromList={fromList}
            />
          ),
        )}
      </div>
    );
  }

  return (
    <div className={variant === "grid" ? "rs-compact-grid" : "rs-grid"}>
      {clips.map((clip) => (
        <ClipCard
          key={clip.clipId}
          clip={clip}
          categories={categories}
          compact={variant === "grid"}
        />
      ))}
    </div>
  );
}

/** Chooses (or clears) every loaded clip under one heading. */
function HeadingCheck({
  label,
  clipIds,
  choosing,
}: {
  label: string;
  clipIds: string[];
  choosing: ClipListChoosing;
}) {
  const all = clipIds.every((clipId) => isChosen(choosing.selection, clipId));
  const some =
    !all && clipIds.some((clipId) => isChosen(choosing.selection, clipId));
  return (
    <button
      type="button"
      role="checkbox"
      aria-checked={all ? true : some ? "mixed" : false}
      className={`rs-row-check rs-month-check${all ? " chosen" : some ? " partly" : ""}`}
      aria-label={label}
      onClick={() => choosing.onSet(clipIds, !all)}
    >
      <IconCheck size={14} aria-hidden="true" />
    </button>
  );
}
