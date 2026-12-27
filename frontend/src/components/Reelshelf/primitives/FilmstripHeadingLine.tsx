import type { ReactNode } from "react";
import { commonCopy } from "@/copy/common";
import type { FilmstripHeading } from "./filmstripItems";

/** Whether a heading says its year: months always, a night only when it isn't this year's. */
export function headingShowsYear(heading: FilmstripHeading) {
  return (
    heading.groupBy === "month" || heading.year !== new Date().getFullYear()
  );
}

/** The line above a month's or a night's clips. */
export function FilmstripHeadingLine({
  heading,
  counted = true,
  children,
}: {
  heading: FilmstripHeading;
  /** False while there may be more of this night to load, so its count isn't known. */
  counted?: boolean;
  /** Goes before the title, such as the check that chooses all its clips. */
  children?: ReactNode;
}) {
  const night = heading.groupBy === "night";
  return (
    <h3 className={night ? "rs-month rs-night" : "rs-month"}>
      {children}
      <span className="rs-display">{heading.title}</span>
      {headingShowsYear(heading) ? (
        <span className="rs-month-year">{heading.year}</span>
      ) : null}
      {night && counted ? (
        <span className="rs-night-count">
          {commonCopy.clips(heading.clipIds.length)}
        </span>
      ) : null}
    </h3>
  );
}
