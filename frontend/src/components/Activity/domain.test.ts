import { describe, expect, it } from "vitest";
import {
  activityImageUrl,
  correctDrift,
  expectedPosition,
  type RoomPlayback,
} from "./domain";

const playback = (overrides: Partial<RoomPlayback> = {}): RoomPlayback => ({
  itemId: "i",
  ownerDiscordUserId: "alice",
  clip: {
    clipId: "c",
    videoId: "v",
    title: "Triple",
    game: "Apex Legends",
    ownerName: "Alice",
    durationSeconds: 30,
    media: {
      host: "r2",
      path: "clips/c/v1",
      type: "video/mp4",
      hasThumbnail: true,
    },
  },
  playing: true,
  positionSeconds: 10,
  updatedAt: "2026-10-02T20:00:00.000Z",
  ...overrides,
});

const at = (iso: string) => Date.parse(iso);

describe("Activity domain", () => {
  it("computes expectedPosition with elapsed time, server clock offset, pause hold, >=0 clamp, and duration cap", () => {
    expect(
      expectedPosition(playback(), 0, at("2026-10-02T20:00:02.500Z")),
    ).toBeCloseTo(12.5);
    expect(
      expectedPosition(
        playback({ playing: false }),
        0,
        at("2026-10-02T20:00:09Z"),
      ),
    ).toBe(10);
    expect(
      expectedPosition(playback(), 3_000, at("2026-10-02T20:00:00Z")),
    ).toBeCloseTo(13);
    // Negative elapsed time (updatedAt ahead of clock) clamps elapsed to >= 0.
    expect(
      expectedPosition(playback(), 0, at("2026-10-02T19:59:55.000Z")),
    ).toBe(10);
    // Never exceeds clip duration.
    expect(expectedPosition(playback(), 0, at("2026-10-02T20:05:00Z"))).toBe(
      30,
    );
  });

  it("corrects drift using none (<=0.15s), clamped playbackRate (<=1s), or seek (>1s)", () => {
    expect(correctDrift(10, 10.1)).toEqual({ kind: "none" });
    expect(correctDrift(0, 0.15)).toEqual({ kind: "none" });
    expect(correctDrift(0, 0.16)).toMatchObject({ kind: "rate" });

    expect(correctDrift(10, 10.4)).toEqual({ kind: "rate", playbackRate: 1.1 });
    expect(correctDrift(10, 11)).toEqual({ kind: "rate", playbackRate: 1.1 });
    const ahead = correctDrift(10.3, 10);
    expect(ahead.kind === "rate" && ahead.playbackRate).toBeCloseTo(0.9);

    expect(correctDrift(10, 11.01)).toEqual({ kind: "seek", to: 11.01 });
    expect(correctDrift(4, 10)).toEqual({ kind: "seek", to: 10 });
  });

  it("rewrites Discord CDN URLs through the Activity URL mapping", () => {
    expect(
      activityImageUrl("https://cdn.discordapp.com/avatars/1/abc.png"),
    ).toBe("/discord-cdn/avatars/1/abc.png");
    expect(activityImageUrl("https://other.example/img.png")).toBe(
      "https://other.example/img.png",
    );
    expect(activityImageUrl(null)).toBeNull();
  });
});
