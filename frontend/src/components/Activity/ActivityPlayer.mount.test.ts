// @vitest-environment jsdom
import { BrowserHost, Html } from "@effect/ui/html";
import { Effect, Fiber, Layer, Schema, Stream } from "effect";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ActivityPlayer, ActivityPlayerProps } from "./ActivityPlayer";
import type { RoomPlayback } from "./domain";
import { ActivityBackend } from "./services";

const PlayerHarness = Html.component({
  name: "PlayerHarness",
  props: ActivityPlayerProps,
  model: Schema.Null,
  message: Schema.Never,
}).make({
  init: () => null,
  update: ($) => $.model,
  view: (h) =>
    h.div.children(
      ActivityPlayer(h, {
        props: h.props,
        slots: { overlay: [] },
      }),
    ),
});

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

    // Emit volumechange synchronously when startPlaying forces muted = true,
    // exercising the race before MutedForAutoplay reaches the Model.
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

    // Step 1: host joins without clicking; play() with sound fails -> forced muted autoplay.
    video.dispatchEvent(new Event("loadedmetadata"));
    await flush();

    expect(playSpy).toHaveBeenCalledTimes(2);
    expect(video.muted).toBe(true);
    expect(window.localStorage.getItem(volumeStorageKey)).toBeNull();
    expect(container.querySelector(".rs-activity-unmute")).toBeTruthy();

    // Step 2: host unmutes with the video's own control and sets volume.
    video.volume = 0.7;
    video.muted = false;
    await flush();

    expect(container.querySelector(".rs-activity-unmute")).toBeNull();
    expect(JSON.parse(window.localStorage.getItem(volumeStorageKey)!)).toEqual({
      volume: 0.7,
      muted: false,
    });

    // Step 3: host pauses/seeks -> room echoes updated playback -> volume/mute must stay untouched.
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

    // Simulate follower drift correction having nudged playbackRate.
    video.playbackRate = 1.1;

    rootHandle!.setProps({
      playback: makePlayback(),
      isHost: true,
    });
    await flush();

    expect(video.playbackRate).toBe(1);

    await Effect.runPromise(Fiber.interrupt(fiber));
  });
});
