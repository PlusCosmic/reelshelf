// @vitest-environment jsdom
import { BrowserHost, Html } from "@effect/ui/html";
import { Effect, Fiber, Layer, Schema, Stream } from "effect";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ActivityPlayer, ActivityPlayerProps } from "./ActivityPlayer";
import type { RoomPlayback } from "./domain";
import { ActivityBackend } from "./services";

function makeHarness(onPause?: (positionSeconds: number) => void) {
  return Html.component({
    name: "PlayerHarness",
    props: ActivityPlayerProps,
    model: Schema.Null,
    message: Schema.Struct({
      _tag: Schema.Literal("Paused"),
      positionSeconds: Schema.Number,
    }),
  }).make({
    init: () => null,
    update: ($, message) => {
      onPause?.(message.positionSeconds);
      return $.model;
    },
    view: (h) =>
      h.div.children(
        ActivityPlayer(h, {
          props: h.props,
          slots: { overlay: [] },
          onEmit: (event) =>
            event._tag === "RequestedPause"
              ? {
                  _tag: "Paused" as const,
                  positionSeconds: event.positionSeconds,
                }
              : undefined,
        }),
      ),
  });
}

const PlayerHarness = makeHarness();

const volumeStorageKey = "reelshelf.activity.volume";

function makePlayback(overrides: Partial<RoomPlayback> = {}): RoomPlayback {
  return {
    itemId: "item-1",
    ownerDiscordUserId: "alice",
    playing: true,
    positionSeconds: 5,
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
        hasThumbnail: true,
      },
    },
    ...overrides,
  };
}

const dummyBackendLayer = Layer.succeed(
  ActivityBackend,
  ActivityBackend.of({
    connect: Effect.fail("unused"),
    fetchGames: Effect.succeed([]),
    fetchClips: () => Effect.succeed({ clips: [], hasMore: false }),
    roomEvents: () => Stream.empty,
    invoke: () => Effect.void,
    retryConnection: Effect.void,
    clockOffsetMs: Effect.succeed(0),
  }),
);

async function flush(rounds = 3) {
  for (let i = 0; i < rounds; i++) {
    await new Promise((resolve) => requestAnimationFrame(resolve));
    await new Promise((resolve) => setTimeout(resolve, 0));
  }
}

describe("ActivityPlayer DOM mount", () => {
  let container: HTMLDivElement;

  beforeEach(() => {
    window.localStorage.clear();
    container = document.createElement("div");
    document.body.appendChild(container);
    vi.spyOn(HTMLMediaElement.prototype, "canPlayType").mockReturnValue(
      "probably",
    );
    vi.spyOn(HTMLMediaElement.prototype, "load").mockImplementation(
      () => undefined,
    );
  });

  afterEach(() => {
    container.remove();
    vi.restoreAllMocks();
  });

  it("does not save forced autoplay mute, and keeps host unmuted across subsequent playback updates", async () => {
    const playSpy = vi
      .spyOn(HTMLMediaElement.prototype, "play")
      .mockImplementation(function (this: HTMLMediaElement) {
        if (!this.muted) {
          return Promise.reject(new DOMException("NotAllowedError"));
        }
        return Promise.resolve();
      });

    let rootHandle: {
      setProps: (props: {
        readonly playback: RoomPlayback;
        readonly isHost: boolean;
      }) => void;
    } | null = null;

    const program = Effect.scoped(
      Effect.gen(function* () {
        rootHandle = yield* BrowserHost.mountEffect(
          PlayerHarness,
          { playback: makePlayback(), isHost: true },
          container,
        );
        yield* Effect.never;
      }).pipe(Effect.provide(dummyBackendLayer)),
    );

    const fiber = Effect.runFork(program);
    await flush();

    const video = container.querySelector("video")!;
    expect(video).toBeTruthy();

    let mutedValue = video.muted;
    Object.defineProperty(video, "muted", {
      configurable: true,
      get: () => mutedValue,
      set: (next: boolean) => {
        const changed = mutedValue !== next;
        mutedValue = next;
        if (changed) video.dispatchEvent(new Event("volumechange"));
      },
    });

    video.dispatchEvent(new Event("loadedmetadata"));
    await flush();

    expect(playSpy).toHaveBeenCalledTimes(2);
    expect(video.muted).toBe(true);
    expect(window.localStorage.getItem(volumeStorageKey)).toBeNull();
    expect(container.querySelector(".rs-activity-unmute")).toBeTruthy();

    video.volume = 0.7;
    video.muted = false;
    await flush();

    expect(container.querySelector(".rs-activity-unmute")).toBeNull();
    expect(JSON.parse(window.localStorage.getItem(volumeStorageKey)!)).toEqual({
      volume: 0.7,
      muted: false,
    });

    rootHandle!.setProps({
      playback: makePlayback({ playing: false, positionSeconds: 12 }),
      isHost: true,
    });
    await flush();

    expect(video.muted).toBe(false);
    expect(video.volume).toBe(0.7);

    await Effect.runPromise(Fiber.interrupt(fiber));
  });

  it("resets nudged follower playbackRate to 1 when promoted to host", async () => {
    vi.spyOn(HTMLMediaElement.prototype, "play").mockResolvedValue();

    let rootHandle: {
      setProps: (props: {
        readonly playback: RoomPlayback;
        readonly isHost: boolean;
      }) => void;
    } | null = null;

    const program = Effect.scoped(
      Effect.gen(function* () {
        rootHandle = yield* BrowserHost.mountEffect(
          PlayerHarness,
          { playback: makePlayback(), isHost: false },
          container,
        );
        yield* Effect.never;
      }).pipe(Effect.provide(dummyBackendLayer)),
    );

    const fiber = Effect.runFork(program);
    await flush();

    const video = container.querySelector("video")!;
    video.dispatchEvent(new Event("loadedmetadata"));
    await flush();

    video.playbackRate = 1.1;

    rootHandle!.setProps({
      playback: makePlayback(),
      isHost: true,
    });
    await flush();

    expect(video.playbackRate).toBe(1);

    await Effect.runPromise(Fiber.interrupt(fiber));
  });

  it("reports host pause when muted autoplay is also refused, and syncs follower drift seek and pause", async () => {
    // Part 1: host play() rejects even when muted -> emits ReportedPause -> RequestedPause.
    const pausedAt: Array<number> = [];
    vi.spyOn(HTMLMediaElement.prototype, "play").mockRejectedValue(
      new DOMException("NotAllowedError"),
    );

    const hostHarness = makeHarness((pos) => pausedAt.push(pos));
    const hostFiber = Effect.runFork(
      Effect.scoped(
        Effect.gen(function* () {
          yield* BrowserHost.mountEffect(
            hostHarness,
            {
              playback: makePlayback({
                positionSeconds: 7,
                updatedAt: new Date(Date.now() + 60_000).toISOString(),
              }),
              isHost: true,
            },
            container,
          );
          yield* Effect.never;
        }).pipe(Effect.provide(dummyBackendLayer)),
      ),
    );
    await flush();

    const hostVideo = container.querySelector("video")!;
    hostVideo.dispatchEvent(new Event("loadedmetadata"));
    await flush();

    expect(pausedAt).toEqual([7]);
    await Effect.runPromise(Fiber.interrupt(hostFiber));

    // Part 2: follower seeks on large drift (> 1s) and pauses + snaps when room pauses.
    container.innerHTML = "";
    let isPaused = true;
    vi.spyOn(HTMLMediaElement.prototype, "play").mockImplementation(() => {
      isPaused = false;
      return Promise.resolve();
    });
    const pauseSpy = vi
      .spyOn(HTMLMediaElement.prototype, "pause")
      .mockImplementation(() => {
        isPaused = true;
      });

    let rootHandle: {
      setProps: (props: {
        readonly playback: RoomPlayback;
        readonly isHost: boolean;
      }) => void;
    } | null = null;

    const futureIso = new Date(Date.now() + 60_000).toISOString();
    const followerFiber = Effect.runFork(
      Effect.scoped(
        Effect.gen(function* () {
          rootHandle = yield* BrowserHost.mountEffect(
            PlayerHarness,
            {
              playback: makePlayback({
                playing: true,
                positionSeconds: 5,
                updatedAt: futureIso,
              }),
              isHost: false,
            },
            container,
          );
          yield* Effect.never;
        }).pipe(Effect.provide(dummyBackendLayer)),
      ),
    );
    await flush();

    const followerVideo = container.querySelector("video")!;
    Object.defineProperty(followerVideo, "paused", {
      configurable: true,
      get: () => isPaused,
    });
    followerVideo.dispatchEvent(new Event("loadedmetadata"));
    await flush();

    expect(isPaused).toBe(false);
    expect(followerVideo.currentTime).toBe(5);

    // Room jumps to 20s while follower is still at 5s -> seeks directly and resets playbackRate.
    followerVideo.playbackRate = 1.1;
    rootHandle!.setProps({
      playback: makePlayback({
        playing: true,
        positionSeconds: 20,
        updatedAt: futureIso,
      }),
      isHost: false,
    });
    await flush();

    expect(followerVideo.currentTime).toBe(20);
    expect(followerVideo.playbackRate).toBe(1);

    // Room pauses at 12s -> follower pauses and snaps to 12s.
    rootHandle!.setProps({
      playback: makePlayback({
        playing: false,
        positionSeconds: 12,
        updatedAt: futureIso,
      }),
      isHost: false,
    });
    await flush();

    expect(pauseSpy).toHaveBeenCalled();
    expect(followerVideo.currentTime).toBe(12);
    expect(followerVideo.playbackRate).toBe(1);

    await Effect.runPromise(Fiber.interrupt(followerFiber));
  });
});
