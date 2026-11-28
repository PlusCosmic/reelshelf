import { Query } from "@effect/ui";
import {
  HtmlLocator,
  HtmlPlay,
  TestGlobalEvents,
} from "@effect/ui/html/testing";
import { Locator, TestHost } from "@effect/ui/testing";
import { assert, describe, it } from "@effect/vitest";
import { Effect, Layer, PubSub, Stream } from "effect";
import { TestClock } from "effect/testing";
import { ActivityApp } from "./ActivityApp";
import {
  WatchRoomAction,
  WatchRoomEvent,
  type ActivitySession,
  type RoomState,
} from "./domain";
import { ActivityBackend } from "./services";

const testSession: ActivitySession = {
  participant: {
    discordUserId: "alice",
    name: "Alice",
    avatarUrl: null,
    isMember: true,
  },
  roomTokenExpiresAtMs: Date.parse("2026-11-28T18:00:00.000Z"),
};

const initialRoomState: RoomState = {
  version: 1,
  hostDiscordUserId: "alice",
  participants: [
    {
      discordUserId: "alice",
      name: "Alice",
      avatarUrl: null,
      isMember: true,
      isHost: true,
    },
    {
      discordUserId: "sam",
      name: "Sam",
      avatarUrl: null,
      isMember: false,
      isHost: false,
    },
  ],
  playback: {
    itemId: "item-1",
    ownerDiscordUserId: "alice",
    playing: true,
    positionSeconds: 0,
    updatedAt: "2026-11-28T16:00:00.000Z",
    clip: {
      clipId: "clip-1",
      videoId: "vid-1",
      title: "Final ring clutch",
      game: "Apex Legends",
      ownerName: "Alice",
      durationSeconds: 30,
      media: {
        host: "r2",
        path: "clips/c1",
        type: "video/mp4",
        hasThumbnail: false,
      },
    },
  },
  queue: [
    {
      itemId: "item-2",
      clipId: "clip-2",
      title: "Mirage B-site ace",
      game: "Counter-Strike 2",
      ownerName: "Alice",
      ownerDiscordUserId: "alice",
      durationSeconds: 40,
    },
  ],
  queueLocked: false,
  serverTime: "2026-11-28T16:00:00.000Z",
};

describe("ActivityApp & ActivityRoom (Effect UI)", () => {
  it.effect("retries a failed handshake and lands in the live watch room", () =>
    Effect.gen(function* () {
      let attempts = 0;
      const invoked: Array<WatchRoomAction> = [];
      const events = yield* PubSub.unbounded<WatchRoomEvent>();

      const backend = Layer.succeed(
        ActivityBackend,
        ActivityBackend.of({
          connect: Effect.suspend(() => {
            attempts += 1;
            return attempts === 1
              ? Effect.fail("The watch room isn't switched on yet.")
              : Effect.succeed(testSession);
          }),
          fetchGames: Effect.succeed([]),
          fetchClips: () =>
            Effect.succeed({
              clips: [
                {
                  clipId: "clip-3",
                  videoId: "vid-3",
                  title: "Kraber no-scope",
                  game: "Apex Legends",
                  durationSeconds: 18,
                  createdAtIso: "2026-11-28T15:00:00.000Z",
                  ready: true,
                  media: null,
                },
              ],
              hasMore: false,
            }),
          roomEvents: () =>
            Stream.concat(
              Stream.fromIterable([
                WatchRoomEvent.StatusChanged({ status: "connected" }),
                WatchRoomEvent.StateReceived({ state: initialRoomState }),
              ]),
              Stream.fromPubSub(events),
            ),
          invoke: (action) =>
            Effect.gen(function* () {
              invoked.push(action);
              if (action._tag === "React") {
                yield* PubSub.publish(
                  events,
                  WatchRoomEvent.ReactionReceived({
                    reaction: {
                      itemId: "item-1",
                      discordUserId: "alice",
                      name: "Alice",
                      emoji: action.emoji,
                    },
                  }),
                );
              }
            }),
          retryConnection: Effect.void,
          clockOffsetMs: Effect.succeed(0),
        }),
      );

      const testLayer = Layer.mergeAll(
        backend,
        Query.layer(),
        TestHost.layer(),
        TestGlobalEvents.layer,
      );

      yield* Effect.gen(function* () {
        const play = yield* HtmlPlay.make(ActivityApp, {});

        // First attempt failed -> shows failure copy and Try again button.
        yield* play
          .expect(Locator.text("The watch room isn't switched on yet."))
          .toExist();

        yield* play.click(HtmlLocator.role("button", { name: "Try again" }));

        // Connected -> shows room, participants, now playing, queue, and picker.
        yield* play.expect(Locator.text("Final ring clutch")).toExist();
        yield* play.expect(Locator.text("Mirage B-site ace")).toExist();
        yield* play.expect(Locator.text("Kraber no-scope")).toExist();

        // Picking a clip emits AddToQueue.
        yield* play.click(
          HtmlLocator.role("button", {
            name: "Add Kraber no-scope to the queue",
          }),
        );
        assert.deepStrictEqual(
          invoked.at(-1),
          WatchRoomAction.AddToQueue({ clipId: "clip-3" }),
        );

        // Sending a reaction renders it and expires it after 2600ms via TestClock.
        const floatingReaction = Locator.attr("class", "rs-activity-reaction");
        yield* play.click(HtmlLocator.role("button", { name: "React 🔥" }));
        yield* play.expect(floatingReaction).toExist();

        yield* TestClock.adjust("2599 millis");
        yield* play.expect(floatingReaction).toExist();

        yield* TestClock.adjust("1 millis");
        yield* play.expect(floatingReaction).toBeAbsent();

        // Full view expands and closes on Escape via document keydown Subscription.
        const expand = HtmlLocator.role("button", { name: "Full view" });
        yield* play.click(expand);
        yield* play
          .expect(HtmlLocator.role("button", { name: "Exit full view" }))
          .toExist();

        yield* TestGlobalEvents.fire("document", "keydown", { key: "Escape" });
        yield* play.expect(expand).toExist();
      }).pipe(Effect.provide(testLayer));
    }),
  );
});
