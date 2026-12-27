import type { GameCategoryResponse } from "@/api-client";
import { LoadMore } from "@pluscosmic/ui";
import { libraryCopy } from "@/copy/library";
import { useClipsInfinite, type ClipsFilters } from "@/hooks/clips.queries";
import type { ClipListSearch } from "./libraryList";
import { ClipGrid, type ClipListChoosing } from "./primitives/ClipViews";
import type { FilmstripGrouping } from "./primitives/filmstripItems";

/** Placeholder rows shaped like the filmstrip, shown while a page of clips is on its way. */
function SkeletonRows({ count }: { count: number }) {
  return (
    <div className="rs-filmstrip" aria-hidden="true">
      {Array.from({ length: count }, (_, index) => (
        <div className="rs-row rs-row-skeleton" key={index}>
          <span className="rs-skeleton rs-skeleton-thumb" />
          <span className="rs-row-body">
            <span className="rs-skeleton rs-skeleton-title" />
            <span className="rs-skeleton rs-skeleton-meta" />
          </span>
        </div>
      ))}
    </div>
  );
}

/**
 * A grid that pages through the clips endpoint. Filtering and searching happen server-side, so a
 * category larger than one page still matches on clips that have not been fetched yet.
 */
export function PagedClipGrid({
  filters,
  categories,
  variant = "poster",
  enabled = true,
  groupBy,
  showGame = true,
  linkSearch,
  choosing,
}: {
  filters: ClipsFilters;
  categories: GameCategoryResponse[];
  variant?: "poster" | "grid" | "filmstrip";
  enabled?: boolean;
  groupBy?: FilmstripGrouping;
  showGame?: boolean;
  /** The list's filters, carried on each clip's link so the clip page can go back to them. */
  linkSearch?: ClipListSearch;
  choosing?: ClipListChoosing;
}) {
  const query = useClipsInfinite(filters, enabled);
  const clips = query.data?.pages.flatMap((page) => page.clips) ?? [];
  const rows = variant === "filmstrip";

  if (query.isLoading)
    return rows ? (
      <SkeletonRows count={4} />
    ) : (
      <div className="rs-empty">{libraryCopy.list.loading}</div>
    );
  // A page that fails partway through keeps the clips already on screen; LoadMore offers the retry.
  if (query.isError && clips.length === 0)
    return <div className="rs-empty">{libraryCopy.list.loadFailed}</div>;

  return (
    <>
      <ClipGrid
        clips={clips}
        categories={categories}
        variant={variant}
        groupBy={groupBy}
        hasMore={query.hasNextPage}
        showGame={showGame}
        linkSearch={linkSearch}
        choosing={choosing}
        fromList={rows}
      />
      {rows && query.isFetchingNextPage ? <SkeletonRows count={3} /> : null}
      <LoadMore label={libraryCopy.clipsNoun} query={query} />
    </>
  );
}
