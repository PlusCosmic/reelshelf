import type { Clip } from "@/api-client";
import {
  gamingSessionBounds,
  gamingSessionDate,
} from "@/shared/utils/gamingSession";

const monthFormatter = new Intl.DateTimeFormat(undefined, { month: "long" });
const nightFormatter = new Intl.DateTimeFormat(undefined, {
  weekday: "long",
  day: "numeric",
  month: "long",
});

/** What a filmstrip in date order is headed by: each month, or each night of play (5am to 5am). */
export type FilmstripGrouping = "month" | "night";

export type FilmstripHeading = {
  kind: "heading";
  groupBy: FilmstripGrouping;
  key: string;
  title: string;
  year: number;
  clipIds: string[];
};
type FilmstripItem = FilmstripHeading | { kind: "clip"; clip: Clip };

function headingFor(clip: Clip, groupBy: FilmstripGrouping): FilmstripHeading {
  const recorded = new Date(clip.createdAt);
  // A clip from 2am belongs to the evening before, whose month and year it takes too.
  const day =
    groupBy === "night" ? gamingSessionBounds(recorded).day : recorded;
  return {
    kind: "heading",
    groupBy,
    key:
      groupBy === "night"
        ? gamingSessionDate(recorded)
        : `${day.getFullYear()}-${day.getMonth()}`,
    title: (groupBy === "night" ? nightFormatter : monthFormatter).format(day),
    year: day.getFullYear(),
    clipIds: [],
  };
}

/** Interleaves a heading wherever the recording month, or night, changes. */
export function filmstripItems(
  clips: Clip[],
  groupBy: FilmstripGrouping | undefined,
): FilmstripItem[] {
  if (!groupBy) return clips.map((clip) => ({ kind: "clip", clip }));

  const items: FilmstripItem[] = [];
  let heading: FilmstripHeading | null = null;
  for (const clip of clips) {
    const next = headingFor(clip, groupBy);
    if (next.key !== heading?.key) {
      heading = next;
      items.push(heading);
    }
    heading.clipIds.push(clip.clipId);
    items.push({ kind: "clip", clip });
  }
  return items;
}
