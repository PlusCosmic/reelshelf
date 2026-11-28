import { Component } from "@effect/ui";
import { HtmlLocator, HtmlScene } from "@effect/ui/html/testing";
import { Story } from "@effect/ui/testing";
import { assert, describe, it } from "@effect/vitest";
import { Effect } from "effect";
import {
  ActivityPlayer,
  ActivityPlayerEvents,
  ActivityPlayerMessage,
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

describe("ActivityPlayer (Story & Scene)", () => {
  it.effect(
    "story: emits host playback events and persists volume changes",
    () =>
      Effect.gen(function* () {
        const s = yield* Story.make(ActivityPlayer, {
          playback: samplePlayback,
          isHost: true,
        });

        s.send(
          ActivityPlayerMessage.ReportedHostPlay({ positionSeconds: 12 }),
        ).emitted(ActivityPlayerEvents.RequestedPlay({ positionSeconds: 12 }));

        s.send(
          ActivityPlayerMessage.ReportedHostEnded({ itemId: "item-1" }),
        ).emitted(ActivityPlayerEvents.RequestedEnded({ itemId: "item-1" }));

        s.send(ActivityPlayerMessage.MutedForAutoplay());
        assert.isTrue(s.model.mutedForAutoplay);

        s.send(ActivityPlayerMessage.ClickedTurnSoundOn())
          .expectExact(SaveActivityVolume)
          .resolve(SaveActivityVolume, Component.noop);
        assert.isFalse(s.model.mutedForAutoplay);
        assert.isFalse(s.model.muted);
      }),
  );

  it.effect(
    "scene: renders autoplay unmute button and playback error alert",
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
          .expectExact(SaveActivityVolume)
          .resolve(SaveActivityVolume, Component.noop)
          .expectMount(
            AttachActivityVideo({
              playback: samplePlayback,
              isHost: false,
              volume: 1,
              muted: false,
              mutedForAutoplay: false,
            }),
          )
          .expect(HtmlLocator.role("button", { name: "Turn sound on" }))
          .toBeAbsent();

        s.mounted(AttachActivityVideo, {
          _tag: "FailedPlayback",
          itemId: "item-1",
        })
          .expect(HtmlLocator.role("alert"))
          .toHaveText("This clip couldn't be played here.");
      }),
  );
});
