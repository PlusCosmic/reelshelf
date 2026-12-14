import { createFileRoute } from "@tanstack/react-router";
import { ClipPlayerPage } from "@/components/Reelshelf/ClipPlayerPage";
import {
  readClipListSearch,
  type ClipListSearch,
} from "@/components/Reelshelf/libraryList";

export const Route = createFileRoute("/games/$slug/$clipId")({
  component: ClipDetailRoute,
  // Carries the library list the clip was opened from (its filters, and from=library for every game) so back
  // returns to it and next steps through it.
  validateSearch: (search: Record<string, unknown>): ClipListSearch =>
    readClipListSearch(search),
});

function ClipDetailRoute() {
  const { slug, clipId } = Route.useParams();
  const list = Route.useSearch();
  return <ClipPlayerPage slug={slug} clipId={clipId} list={list} />;
}
