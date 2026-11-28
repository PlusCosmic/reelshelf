import { Query } from "@effect/ui";
import { Effect, Option, Schema } from "effect";
import { ActivityClipOrder, ActivityClipsPage, ActivityGame } from "./domain";
import { ActivityBackend } from "./services";

/**
 * The member's games as spines, loaded once so their order and counts stay put while switching between them.
 * Failures degrade cleanly to an empty list: the picker still lists every clip, just without game filters.
 */
export class OwnGamesQuery extends Query.Service<OwnGamesQuery>()(
  "activity/OwnGames",
  {
    success: Schema.Array(ActivityGame),
    staleTime: "Infinity",
  },
) {
  static readonly layer = this.toLayer(
    Effect.gen(function* () {
      const backend = yield* ActivityBackend;
      return () =>
        backend.fetchGames.pipe(Effect.catch(() => Effect.succeed([])));
    }),
  );
}

/**
 * The member's own clips, paged with "Load more". Uses the live room token inside `ActivityBackend`
 * so a renewed token never invalidates or reloads the current list.
 */
export class OwnClipsQuery extends Query.InfiniteService<OwnClipsQuery>()(
  "activity/OwnClips",
  {
    args: {
      search: Schema.String,
      gameId: Schema.NullOr(Schema.String),
      order: ActivityClipOrder,
      fromMs: Schema.NullOr(Schema.Number),
      toMs: Schema.NullOr(Schema.Number),
    },
    page: ActivityClipsPage,
    items: (page) => page.clips,
    key: (clip) => clip.clipId,
    error: Schema.String,
    cursor: Schema.Number,
    next: (lastPage, pages) =>
      lastPage.hasMore ? Option.some(pages.length + 1) : Option.none(),
    staleTime: "30 seconds",
  },
) {
  static readonly layer = this.toLayer(
    Effect.gen(function* () {
      const backend = yield* ActivityBackend;
      return (args, cursor) =>
        backend.fetchClips({
          search: args.search,
          page: Option.getOrElse(cursor, () => 1),
          gameId: args.gameId,
          order: args.order,
          fromMs: args.fromMs,
          toMs: args.toMs,
        });
    }),
  );
}
