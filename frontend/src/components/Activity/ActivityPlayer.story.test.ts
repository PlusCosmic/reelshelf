import { Component } from "@effect/ui";
import { HtmlLocator, HtmlScene } from "@effect/ui/html/testing";
import { describe, it } from "@effect/vitest";
import { Effect } from "effect";
import {
  ActivityPlayer,
  ActivityPlayerEvents,
  AttachActivityVideo,
  SaveActivityVolume,
} from "./ActivityPlayer";
import type { RoomPlayback } from "./domain";

const samplePlayback: RoomPlayback = {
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
};

describe("ActivityPlayer (Scene)", () => {
  it.effect(
    "emits host events, handles autoplay unmute, follower volume controls, and playback errors",
    () =>
      Effect.gen(function* () {
        const s = yield* HtmlScene.make(
          ActivityPlayer,
          { playback: samplePlayback, isHost: false },
          { slots: (h) => ({ overlay: h.span("overlay") }) },
        );

        s.expectMount(
          AttachActivityVideo({
            playback: samplePlayback,
            isHost: false,
            volume: 1,
            muted: false,
            mutedForAutoplay: false,
          }),
        );

        // Mounted playback events forward to parent room actions.
        s.mounted(AttachActivityVideo, {
          _tag: "ReportedPlay",
          positionSeconds: 12,
        }).emitted(ActivityPlayerEvents.RequestedPlay({ positionSeconds: 12 }));

        s.mounted(AttachActivityVideo, {
          _tag: "ReportedEnded",
          itemId: "item-1",
        }).emitted(ActivityPlayerEvents.RequestedEnded({ itemId: "item-1" }));

        // Autoplay mute shows unmute button and clears on click while saving preference.
        s.mounted(AttachActivityVideo, { _tag: "MutedForAutoplay" })
          .expectMount(
            AttachActivityVideo({
              playback: samplePlayback,
              isHost: false,
              volume: 1,
              muted: false,
              mutedForAutoplay: true,
            }),
          )
          .expect(HtmlLocator.role("button", { name: "Turn sound on" }))
          .toExist();

        s.click(HtmlLocator.role("button", { name: "Turn sound on" }))
          .expectExact(SaveActivityVolume.make({ volume: 1, muted: false }))
          .resolve(SaveActivityVolume, Component.noop)
          .expect(HtmlLocator.role("button", { name: "Turn sound on" }))
          .toBeAbsent();

        // Follower mute toggle and volume slider persist volume changes.
        s.click(HtmlLocator.role("button", { name: "Mute" }))
          .expectExact(SaveActivityVolume.make({ volume: 1, muted: true }))
          .resolve(SaveActivityVolume, Component.noop)
          .expect(HtmlLocator.role("button", { name: "Unmute" }))
          .toExist();

        s.type(HtmlLocator.role("slider", { name: "Volume" }), "0.4")
          .expectExact(SaveActivityVolume.make({ volume: 0.4, muted: false }))
          .resolve(SaveActivityVolume, Component.noop)
          .expectMount(
            AttachActivityVideo({
              playback: samplePlayback,
              isHost: false,
              volume: 0.4,
              muted: false,
              mutedForAutoplay: false,
            }),
          );

        // Playback failure surfaces the alert.
        s.mounted(AttachActivityVideo, {
          _tag: "FailedPlayback",
          itemId: "item-1",
        })
          .expect(HtmlLocator.role("alert"))
          .toHaveText("This clip couldn't be played here.");
      }),
  );
});
