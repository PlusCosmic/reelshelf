import { Query } from "@effect/ui";
import { HtmlLocator, HtmlPlay } from "@effect/ui/html/testing";
import { Locator, TestHost } from "@effect/ui/testing";
import { assert, describe, it } from "@effect/vitest";
import { Deferred, Effect, Layer, Stream } from "effect";
import { TestClock } from "effect/testing";
import { ActivityClipPicker } from "./ActivityClipPicker";
import type { ActivityClip, ActivityGame } from "./domain";
import { ActivityBackend, type FetchOwnClipsOptions } from "./services";

function makeClip(
  id: string,
  title = `Clip ${id}`,
  game = "Apex Legends",
): ActivityClip {
  return {
    clipId: id,
    videoId: id,
    title,
    game,
    durationSeconds: 30,
    createdAtIso: "2026-11-01T12:00:00.000Z",
    ready: true,
    media: null,
  };
}

function makeTestLayer(options: {
  readonly games?: ReadonlyArray<ActivityGame>;
  readonly getToken: () => string;
  readonly gameCalls: Array<string>;
  readonly clipCalls: Array<{
    readonly token: string;
    readonly options: FetchOwnClipsOptions;
  }>;
  readonly clipsFor?: (opts: FetchOwnClipsOptions) => {
    readonly clips: ReadonlyArray<ActivityClip>;
    readonly hasMore: boolean;
  };
}) {
  const backend = Layer.succeed(
    ActivityBackend,
    ActivityBackend.of({
      connect: Effect.fail("unused"),
      fetchGames: Effect.sync(() => {
        options.gameCalls.push(options.getToken());
        return options.games ?? [];
      }),
      fetchClips: (fetchOptions) =>
        Effect.sync(() => {
          options.clipCalls.push({
            token: options.getToken(),
            options: fetchOptions,
          });
          if (options.clipsFor) return options.clipsFor(fetchOptions);
          return {
            clips: [makeClip(String(fetchOptions.page))],
            hasMore: true,
          };
        }),
      roomEvents: () => Stream.empty,
      invoke: () => Effect.void,
      retryConnection: Effect.void,
      clockOffsetMs: Effect.succeed(0),
    }),
  );

  return Layer.mergeAll(backend, Query.layer(), TestHost.layer());
}

describe("ActivityClipPicker (Effect UI)", () => {
  it.effect(
    "reads the live room token on every request so a renewed token is used without reloading games",
    () => {
      let token = "first-token";
      const gameCalls: Array<string> = [];
      const clipCalls: Array<{
        readonly token: string;
        readonly options: FetchOwnClipsOptions;
      }> = [];

      return Effect.gen(function* () {
        const play = yield* HtmlPlay.make(ActivityClipPicker, {
          queuedClipIds: [],
          disabled: false,
        });

        const loadMore = HtmlLocator.role("button", { name: "Load more" });
        yield* play.expect(loadMore).toExist();
        assert.deepStrictEqual(gameCalls, ["first-token"]);
        assert.strictEqual(clipCalls.length, 1);
        assert.strictEqual(clipCalls[0]?.token, "first-token");
        assert.strictEqual(clipCalls[0]?.options.page, 1);

        // Renewing the token happens inside the backend; the picker keeps its list and uses it next time.
        token = "renewed-token";
        yield* play.click(loadMore);

        assert.strictEqual(clipCalls.length, 2);
        assert.strictEqual(clipCalls[1]?.token, "renewed-token");
        assert.strictEqual(clipCalls[1]?.options.page, 2);
        yield* play.expect(Locator.text("Clip 2")).toExist();

        yield* play.click(HtmlLocator.role("button", { name: "Oldest" }));
        assert.strictEqual(clipCalls.length, 3);
        assert.strictEqual(clipCalls[2]?.token, "renewed-token");
        assert.strictEqual(clipCalls[2]?.options.page, 1);
        assert.strictEqual(clipCalls[2]?.options.order, "oldest");
        assert.strictEqual(gameCalls.length, 1);
      }).pipe(
        Effect.provide(
          makeTestLayer({
            getToken: () => token,
            gameCalls,
            clipCalls,
          }),
        ),
      );
    },
  );

  it.effect(
    "debounces search input by 300ms via TestClock and filters by game spine",
    () => {
      const gameCalls: Array<string> = [];
      const clipCalls: Array<{
        readonly token: string;
        readonly options: FetchOwnClipsOptions;
      }> = [];

      const games: ReadonlyArray<ActivityGame> = [
        {
          id: "g-apex",
          name: "Apex Legends",
          clothColor: "#9e3b33",
          clipCount: 2,
        },
        {
          id: "g-cs2",
          name: "Counter-Strike 2",
          clothColor: "#465578",
          clipCount: 1,
        },
      ];

      return Effect.gen(function* () {
        const play = yield* HtmlPlay.make(ActivityClipPicker, {
          queuedClipIds: [],
          disabled: false,
        });

        assert.strictEqual(clipCalls.length, 1);

        const searchInput = HtmlLocator.role("searchbox", {
          name: "Search your clips",
        });
        yield* play.type(searchInput, "wingman");

        // Still debouncing at 299ms.
        yield* TestClock.adjust("299 millis");
        assert.strictEqual(clipCalls.length, 1);

        // Fires at 300ms.
        yield* TestClock.adjust("1 millis");
        assert.strictEqual(clipCalls.length, 2);
        assert.strictEqual(clipCalls[1]?.options.search, "wingman");

        // Selecting a game spine fetches immediately without waiting on search debounce.
        yield* play.click(
          HtmlLocator.role("button", { name: "Counter-Strike 2, 1 clip" }),
        );
        assert.strictEqual(clipCalls.length, 3);
        assert.strictEqual(clipCalls[2]?.options.gameId, "g-cs2");
      }).pipe(
        Effect.provide(
          makeTestLayer({
            games,
            getToken: () => "tok",
            gameCalls,
            clipCalls,
            clipsFor: (opts) => ({
              clips: [
                makeClip(
                  `${opts.gameId ?? "all"}-${opts.search || "any"}`,
                  opts.search ? `Match: ${opts.search}` : "Default clip",
                ),
              ],
              hasMore: false,
            }),
          }),
        ),
      );
    },
  );

  it.effect(
    "does not show the loading spinner under an existing list while replacing with new filter results",
    () =>
      Effect.gen(function* () {
        const pendingOldest = yield* Deferred.make<{
          readonly clips: ReadonlyArray<ActivityClip>;
          readonly hasMore: boolean;
        }>();

        const backend = Layer.succeed(
          ActivityBackend,
          ActivityBackend.of({
            connect: Effect.fail("unused"),
            fetchGames: Effect.succeed([]),
            fetchClips: (opts) =>
              opts.order === "oldest"
                ? Deferred.await(pendingOldest)
                : Effect.succeed({
                    clips: [makeClip("newest-1", "Newest clip")],
                    hasMore: true,
                  }),
            roomEvents: () => Stream.empty,
            invoke: () => Effect.void,
            retryConnection: Effect.void,
            clockOffsetMs: Effect.succeed(0),
          }),
        );

        const layer = Layer.mergeAll(backend, Query.layer(), TestHost.layer());

        yield* Effect.gen(function* () {
          const play = yield* HtmlPlay.make(ActivityClipPicker, {
            queuedClipIds: [],
            disabled: false,
          });

          yield* play.expect(Locator.text("Newest clip")).toExist();

          // Switching order starts a replace while keeping the existing list dimmed.
          yield* play.click(HtmlLocator.role("button", { name: "Oldest" }));
          yield* play.expect(Locator.text("Newest clip")).toExist();
          yield* play
            .expect(Locator.attr("aria-label", "Loading clips"))
            .toBeAbsent();

          yield* Deferred.succeed(pendingOldest, {
            clips: [makeClip("oldest-1", "Oldest clip")],
            hasMore: false,
          });
          yield* play.expect(Locator.text("Oldest clip")).toExist();
        }).pipe(Effect.provide(layer));
      }),
  );
});
