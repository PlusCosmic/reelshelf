import { Command, Component, Mount, UiSchema } from "@effect/ui";
import { Html } from "@effect/ui/html";
import { Effect, Queue, Schema, Stream } from "effect";
import { activityCopy } from "@/copy/activity";
import { activityStreamSource } from "@/shared/utils/clipMediaUrls";
import { attachStream } from "@/shared/utils/videoStream";
import {
  loadVolume,
  saveVolume,
  type VolumePreference,
} from "@/shared/utils/volumePreference";
import { RoomPlayback, correctDrift, expectedPosition } from "./domain";
import { Volume2Icon, VolumeIcon, VolumeOffIcon } from "./icons";
import { ActivityBackend } from "./services";

/** How often a follower checks its position against the room. */
const syncInterval = "500 millis";

/** This viewer's own volume, remembered in their browser; it never reaches the room. */
const volumeStorageKey = "reelshelf.activity.volume";

const VideoMountEvent = UiSchema.TaggedEnum({
  FailedPlayback: { itemId: Schema.String },
  MutedForAutoplay: {},
  ReportedVolume: { volume: Schema.Number, muted: Schema.Boolean },
  ReportedPlay: { positionSeconds: Schema.Number },
  ReportedPause: { positionSeconds: Schema.Number },
  ReportedSeek: { positionSeconds: Schema.Number },
  ReportedEnded: { itemId: Schema.String },
});
type VideoMountEvent = typeof VideoMountEvent.Type;

const AttachVideoArgs = {
  playback: RoomPlayback,
  isHost: Schema.Boolean,
  volume: Schema.Number,
  muted: Schema.Boolean,
  mutedForAutoplay: Schema.Boolean,
};

/**
 * Binds the `<video>` element to the room's playback: attaches the progressive stream through the
 * Activity's URL Mapping, applies personal volume, reports host controls back to the room, and
 * keeps followers converged on the room's clock.
 */
export const AttachActivityVideo = Mount.makeStream(
  "AttachActivityVideo",
  { args: AttachVideoArgs },
  (video: HTMLVideoElement, initialArgs, changes) =>
    Stream.callback<VideoMountEvent, never, ActivityBackend>(
      Effect.fnUntraced(function* (queue) {
        const backend = yield* ActivityBackend;
        let current = initialArgs;
        let hasAppliedVolume = false;
        let pendingAutoplayMute = false;
        let loadedItemId: string | null = null;
        let loadedStreamKey: string | null = null;
        let detachCurrentStream: (() => void) | null = null;
        let removeLoadedListener: (() => void) | null = null;

        const emit = (event: VideoMountEvent) => {
          Queue.offerUnsafe(queue, event);
        };

        const applyVolume = (args: typeof current) => {
          video.volume = args.volume;
          video.muted = args.muted || args.mutedForAutoplay;
        };

        const startPlaying = () => {
          const startingItemId = current.playback.itemId;
          video.play().catch(() => {
            // This viewer hasn't clicked anything yet, so the browser refuses sound: play muted and offer sound.
            // Mark the forced mute synchronously so the resulting `volumechange` isn't saved as user preference.
            pendingAutoplayMute = true;
            video.muted = true;
            emit(VideoMountEvent.MutedForAutoplay());
            video.play().catch(() => {
              // Refused even muted, with no pause event: the host tells the room it is paused so
              // followers don't play on alone and the room's clock doesn't end a clip nobody saw.
              if (
                current.isHost &&
                loadedItemId === startingItemId &&
                current.playback.itemId === startingItemId
              ) {
                emit(
                  VideoMountEvent.ReportedPause({
                    positionSeconds: video.currentTime,
                  }),
                );
              }
            });
          });
        };

        const readClockOffset = () => Effect.runSync(backend.clockOffsetMs);

        const syncFollower = () => {
          if (current.isHost) return;
          if (loadedItemId !== current.playback.itemId) return;
          const room = current.playback;
          const target = expectedPosition(room, readClockOffset());

          if (!room.playing) {
            if (!video.paused) video.pause();
            video.playbackRate = 1;
            if (Math.abs(video.currentTime - target) > 0.3) {
              video.currentTime = target;
            }
            return;
          }

          // Finished a moment before the host: wait for the room to move on rather than replay from the start.
          if (video.ended && target >= video.duration - 1) return;

          if (video.paused) {
            video.currentTime = target;
            startPlaying();
            return;
          }

          const correction = correctDrift(video.currentTime, target);
          if (correction.kind === "seek") {
            video.playbackRate = 1;
            video.currentTime = correction.to;
          } else {
            video.playbackRate =
              correction.kind === "rate" ? correction.playbackRate : 1;
          }
        };

        const detachStream = () => {
          removeLoadedListener?.();
          removeLoadedListener = null;
          detachCurrentStream?.();
          detachCurrentStream = null;
        };

        const attachIfNeeded = (args: typeof current) => {
          const { itemId, clip } = args.playback;
          const { host, path, type } = clip.media;
          const streamKey = `${itemId}\0${host}\0${path}\0${type ?? ""}`;
          if (streamKey === loadedStreamKey) return;

          detachStream();
          loadedStreamKey = streamKey;
          loadedItemId = null;

          const source = activityStreamSource({ host, path, type });
          const onLoaded = () => {
            loadedItemId = itemId;
            video.currentTime = expectedPosition(
              current.playback,
              readClockOffset(),
            );
            if (current.playback.playing) startPlaying();
          };
          video.addEventListener("loadedmetadata", onLoaded, { once: true });
          removeLoadedListener = () =>
            video.removeEventListener("loadedmetadata", onLoaded);

          const fail = () => emit(VideoMountEvent.FailedPlayback({ itemId }));
          detachCurrentStream = attachStream(video, source ? [source] : [], {
            onFatal: fail,
            onUnsupported: fail,
          });
        };

        const isCurrentHost = () =>
          current.isHost && loadedItemId === current.playback.itemId;

        const onPlay = () => {
          if (isCurrentHost()) {
            emit(
              VideoMountEvent.ReportedPlay({
                positionSeconds: video.currentTime,
              }),
            );
          }
        };
        const onPause = () => {
          if (isCurrentHost()) {
            emit(
              VideoMountEvent.ReportedPause({
                positionSeconds: video.currentTime,
              }),
            );
          }
        };
        const onSeeked = () => {
          if (isCurrentHost()) {
            emit(
              VideoMountEvent.ReportedSeek({
                positionSeconds: video.currentTime,
              }),
            );
          }
        };
        const onEnded = () => {
          if (isCurrentHost()) {
            emit(
              VideoMountEvent.ReportedEnded({
                itemId: current.playback.itemId,
              }),
            );
          }
        };
        const onVolumeChange = () => {
          if (!current.isHost) return;
          if (pendingAutoplayMute && video.muted) {
            pendingAutoplayMute = false;
            return;
          }
          if (current.mutedForAutoplay && video.muted) return;
          pendingAutoplayMute = false;
          emit(
            VideoMountEvent.ReportedVolume({
              volume: video.volume,
              muted: video.muted,
            }),
          );
        };

        yield* Effect.acquireRelease(
          Effect.sync(() => {
            video.addEventListener("play", onPlay);
            video.addEventListener("pause", onPause);
            video.addEventListener("seeked", onSeeked);
            video.addEventListener("ended", onEnded);
            video.addEventListener("volumechange", onVolumeChange);
          }),
          () =>
            Effect.sync(() => {
              video.removeEventListener("play", onPlay);
              video.removeEventListener("pause", onPause);
              video.removeEventListener("seeked", onSeeked);
              video.removeEventListener("ended", onEnded);
              video.removeEventListener("volumechange", onVolumeChange);
              detachStream();
            }),
        );

        // Follower drift-correction loop; automatically cancelled when the video element unmounts.
        yield* Stream.tick(syncInterval).pipe(
          Stream.drop(1),
          Stream.runForEach(() => Effect.sync(syncFollower)),
          Effect.forkScoped,
        );

        // React to every prop/volume change from the component.
        yield* Stream.runForEach(changes, (next) =>
          Effect.sync(() => {
            const previous = current;
            current = next;
            const volumeChanged =
              !hasAppliedVolume ||
              next.volume !== previous.volume ||
              next.muted !== previous.muted ||
              next.mutedForAutoplay !== previous.mutedForAutoplay;
            if (volumeChanged) {
              hasAppliedVolume = true;
              if (!next.mutedForAutoplay) pendingAutoplayMute = false;
              applyVolume(next);
            }
            if (next.isHost !== previous.isHost) {
              video.playbackRate = 1;
            }
            attachIfNeeded(next);
            syncFollower();
          }),
        ).pipe(Effect.forkScoped);
      }),
    ),
);

export const SaveActivityVolume = Command.make(
  "SaveActivityVolume",
  {
    args: {
      volume: Schema.Number,
      muted: Schema.Boolean,
    },
  },
  ({ volume, muted }) =>
    Effect.sync(() => {
      saveVolume(volumeStorageKey, { volume, muted });
    }).pipe(Effect.as(Component.noop)),
);

export const ActivityPlayerProps = Schema.Struct({
  playback: RoomPlayback,
  isHost: Schema.Boolean,
});
export type ActivityPlayerProps = typeof ActivityPlayerProps.Type;

export const ActivityPlayerModel = Schema.Struct({
  failedItemId: Schema.NullOr(Schema.String),
  mutedForAutoplay: Schema.Boolean,
  volume: Schema.Number,
  muted: Schema.Boolean,
});
export type ActivityPlayerModel = typeof ActivityPlayerModel.Type;

export const ActivityPlayerMessage = UiSchema.TaggedEnum({
  FailedPlayback: { itemId: Schema.String },
  MutedForAutoplay: {},
  ReportedHostVolume: { volume: Schema.Number, muted: Schema.Boolean },
  ReportedHostPlay: { positionSeconds: Schema.Number },
  ReportedHostPause: { positionSeconds: Schema.Number },
  ReportedHostSeek: { positionSeconds: Schema.Number },
  ReportedHostEnded: { itemId: Schema.String },
  ClickedTurnSoundOn: {},
  ClickedToggleMute: {},
  UpdatedVolumeSlider: { volume: Schema.Number },
});
export type ActivityPlayerMessage = typeof ActivityPlayerMessage.Type;

export const ActivityPlayerEvents = UiSchema.TaggedEnum({
  RequestedPlay: { positionSeconds: Schema.Number },
  RequestedPause: { positionSeconds: Schema.Number },
  RequestedSeek: { positionSeconds: Schema.Number },
  RequestedEnded: { itemId: Schema.String },
});
export type ActivityPlayerEvents = typeof ActivityPlayerEvents.Type;

function initialVolume(): VolumePreference {
  if (typeof window === "undefined") return { volume: 1, muted: false };
  return loadVolume(volumeStorageKey);
}

/**
 * Plays the room's clip through the Activity's media mapping in a `<video>` driven by the room.
 * The host's controls drive playback and report changes; followers sync to the room's clock.
 */
export const ActivityPlayer = Html.component({
  name: "ActivityPlayer",
  props: ActivityPlayerProps,
  slots: ["overlay"],
  model: ActivityPlayerModel,
  message: ActivityPlayerMessage,
  events: ActivityPlayerEvents,
}).make({
  init: () => {
    const pref = initialVolume();
    return {
      failedItemId: null,
      mutedForAutoplay: false,
      volume: pref.volume,
      muted: pref.muted,
    };
  },
  update: {
    FailedPlayback: ($, { itemId }) => $.evolve({ failedItemId: itemId }),
    MutedForAutoplay: ($) => $.evolve({ mutedForAutoplay: true }),
    ReportedHostVolume: ($, { volume, muted }) =>
      $.evolve({
        volume,
        muted,
        mutedForAutoplay: (current) => (muted ? current : false),
      }).run(SaveActivityVolume.make({ volume, muted })),
    ReportedHostPlay: ($, { positionSeconds }) =>
      $.emit(ActivityPlayerEvents.RequestedPlay({ positionSeconds })),
    ReportedHostPause: ($, { positionSeconds }) =>
      $.emit(ActivityPlayerEvents.RequestedPause({ positionSeconds })),
    ReportedHostSeek: ($, { positionSeconds }) =>
      $.emit(ActivityPlayerEvents.RequestedSeek({ positionSeconds })),
    ReportedHostEnded: ($, { itemId }) =>
      $.emit(ActivityPlayerEvents.RequestedEnded({ itemId })),
    ClickedTurnSoundOn: ($) => {
      const volume = $.model.volume || 1;
      return $.evolve({
        mutedForAutoplay: false,
        volume,
        muted: false,
      }).run(SaveActivityVolume.make({ volume, muted: false }));
    },
    ClickedToggleMute: ($) => {
      const silent =
        $.model.muted || $.model.mutedForAutoplay || $.model.volume === 0;
      const next = silent
        ? { volume: $.model.volume || 1, muted: false }
        : { volume: $.model.volume, muted: true };
      return $.evolve({
        mutedForAutoplay: false,
        volume: next.volume,
        muted: next.muted,
      }).run(SaveActivityVolume.make(next));
    },
    UpdatedVolumeSlider: ($, { volume }) => {
      const muted = volume === 0;
      return $.evolve({
        mutedForAutoplay: false,
        volume,
        muted,
      }).run(SaveActivityVolume.make({ volume, muted }));
    },
  },
  view: (h, model) => {
    const { playback, isHost } = h.props;
    const failed = model.failedItemId === playback.itemId;
    const silent = model.muted || model.mutedForAutoplay || model.volume === 0;

    return h.div.style({ display: "contents" }).children(
      h.div.class("rs-activity-player").children(
        h.video
          .class("rs-activity-video")
          .attrs({
            controls: isHost ? "" : undefined,
            playsinline: "",
            "aria-label": playback.clip.title,
          })
          .onMount(
            AttachActivityVideo({
              playback,
              isHost,
              volume: model.volume,
              muted: model.muted,
              mutedForAutoplay: model.mutedForAutoplay,
            }).pipe(
              Mount.map((event) =>
                VideoMountEvent.match(event, {
                  FailedPlayback: ({ itemId }) =>
                    ActivityPlayerMessage.FailedPlayback({ itemId }),
                  MutedForAutoplay: () =>
                    ActivityPlayerMessage.MutedForAutoplay(),
                  ReportedVolume: ({ volume, muted }) =>
                    ActivityPlayerMessage.ReportedHostVolume({ volume, muted }),
                  ReportedPlay: ({ positionSeconds }) =>
                    ActivityPlayerMessage.ReportedHostPlay({ positionSeconds }),
                  ReportedPause: ({ positionSeconds }) =>
                    ActivityPlayerMessage.ReportedHostPause({
                      positionSeconds,
                    }),
                  ReportedSeek: ({ positionSeconds }) =>
                    ActivityPlayerMessage.ReportedHostSeek({ positionSeconds }),
                  ReportedEnded: ({ itemId }) =>
                    ActivityPlayerMessage.ReportedHostEnded({ itemId }),
                }),
              ),
            ),
          ),
        h.slots.overlay,
        model.mutedForAutoplay &&
          h.button
            .class("rs-primary rs-activity-unmute")
            .attr("type", "button")
            .on("click", ActivityPlayerMessage.ClickedTurnSoundOn())
            .children(activityCopy.player.turnSoundOn),
        failed &&
          h.p
            .class("rs-activity-player-error")
            .attr("role", "alert")
            .children(activityCopy.player.cantPlay),
      ),
      !isHost &&
        h.div.class("rs-activity-volume").children(
          h.button
            .class("rs-icon-button")
            .attrs({
              type: "button",
              "aria-label": silent
                ? activityCopy.player.unmute
                : activityCopy.player.mute,
              "aria-pressed": String(silent),
            })
            .on("click", ActivityPlayerMessage.ClickedToggleMute())
            .children(
              silent
                ? VolumeOffIcon(h, 18)
                : model.volume < 0.5
                  ? Volume2Icon(h, 18)
                  : VolumeIcon(h, 18),
            ),
          h.input
            .attrs({
              type: "range",
              min: "0",
              max: "1",
              step: "0.05",
              "aria-label": activityCopy.player.volume,
            })
            .value(String(silent ? 0 : model.volume))
            .on("input", ({ value }) =>
              ActivityPlayerMessage.UpdatedVolumeSlider({
                volume: Number(value),
              }),
            ),
        ),
    );
  },
});
