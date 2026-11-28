import { UiSchema } from "@effect/ui";
import { Schema } from "effect";

export const ActivityMedia = Schema.Struct({
  host: Schema.String,
  path: Schema.String,
  type: Schema.NullOr(Schema.String),
  hasThumbnail: Schema.Boolean,
});
export type ActivityMedia = typeof ActivityMedia.Type;

export const ActivityClipOrder = Schema.Literals(["newest", "oldest"]);
export type ActivityClipOrder = typeof ActivityClipOrder.Type;

export const ActivityClip = Schema.Struct({
  clipId: Schema.String,
  videoId: Schema.String,
  title: Schema.String,
  game: Schema.String,
  durationSeconds: Schema.Number,
  createdAtIso: Schema.String,
  ready: Schema.Boolean,
  media: Schema.NullOr(ActivityMedia),
});
export type ActivityClip = typeof ActivityClip.Type;

export const ActivityClipsPage = Schema.Struct({
  clips: Schema.Array(ActivityClip),
  hasMore: Schema.Boolean,
});
export type ActivityClipsPage = typeof ActivityClipsPage.Type;

export const ActivityGame = Schema.Struct({
  id: Schema.String,
  name: Schema.String,
  clothColor: Schema.NullOr(Schema.String),
  clipCount: Schema.Number,
});
export type ActivityGame = typeof ActivityGame.Type;

export const ActivityParticipant = Schema.Struct({
  discordUserId: Schema.String,
  name: Schema.String,
  avatarUrl: Schema.NullOr(Schema.String),
  isMember: Schema.Boolean,
});
export type ActivityParticipant = typeof ActivityParticipant.Type;

export const ActivitySession = Schema.Struct({
  participant: ActivityParticipant,
  roomTokenExpiresAtMs: Schema.Number,
});
export type ActivitySession = typeof ActivitySession.Type;

export const NowPlaying = Schema.Struct({
  clipId: Schema.String,
  videoId: Schema.String,
  title: Schema.String,
  game: Schema.String,
  ownerName: Schema.String,
  durationSeconds: Schema.Number,
  media: ActivityMedia,
});
export type NowPlaying = typeof NowPlaying.Type;

export const RoomPlayback = Schema.Struct({
  itemId: Schema.String,
  clip: NowPlaying,
  ownerDiscordUserId: Schema.String,
  playing: Schema.Boolean,
  positionSeconds: Schema.Number,
  updatedAt: Schema.String,
});
export type RoomPlayback = typeof RoomPlayback.Type;

export const RoomParticipant = Schema.Struct({
  discordUserId: Schema.String,
  name: Schema.String,
  avatarUrl: Schema.NullOr(Schema.String),
  isMember: Schema.Boolean,
  isHost: Schema.Boolean,
});
export type RoomParticipant = typeof RoomParticipant.Type;

export const QueueItem = Schema.Struct({
  itemId: Schema.String,
  clipId: Schema.String,
  title: Schema.String,
  game: Schema.String,
  ownerName: Schema.String,
  ownerDiscordUserId: Schema.String,
  durationSeconds: Schema.Number,
});
export type QueueItem = typeof QueueItem.Type;

export const RoomState = Schema.Struct({
  version: Schema.Number,
  hostDiscordUserId: Schema.NullOr(Schema.String),
  participants: Schema.Array(RoomParticipant),
  playback: Schema.NullOr(RoomPlayback),
  queue: Schema.Array(QueueItem),
  queueLocked: Schema.Boolean,
  serverTime: Schema.String,
});
export type RoomState = typeof RoomState.Type;

export const RoomReaction = Schema.Struct({
  itemId: Schema.String,
  discordUserId: Schema.String,
  name: Schema.String,
  emoji: Schema.String,
});
export type RoomReaction = typeof RoomReaction.Type;

export const FloatingReaction = Schema.Struct({
  itemId: Schema.String,
  discordUserId: Schema.String,
  name: Schema.String,
  emoji: Schema.String,
  key: Schema.Number,
  lane: Schema.Number,
});
export type FloatingReaction = typeof FloatingReaction.Type;

export const RoomConnectionStatus = Schema.Literals([
  "connecting",
  "connected",
  "reconnecting",
  "failed",
  "expired",
]);
export type RoomConnectionStatus = typeof RoomConnectionStatus.Type;

export const WatchRoomEvent = UiSchema.TaggedEnum({
  StatusChanged: { status: RoomConnectionStatus },
  StateReceived: { state: RoomState },
  ReactionReceived: { reaction: RoomReaction },
});
export type WatchRoomEvent = typeof WatchRoomEvent.Type;

export const WatchRoomAction = UiSchema.TaggedEnum({
  React: { emoji: Schema.String },
  AddToQueue: { clipId: Schema.String },
  RemoveFromQueue: { itemId: Schema.String },
  MoveInQueue: { itemId: Schema.String, toIndex: Schema.Number },
  LockQueue: { locked: Schema.Boolean },
  PlayNow: { itemId: Schema.String },
  Next: { currentItemId: Schema.NullOr(Schema.String) },
  Play: { positionSeconds: Schema.Number },
  Pause: { positionSeconds: Schema.Number },
  Seek: { positionSeconds: Schema.Number },
});
export type WatchRoomAction = typeof WatchRoomAction.Type;

/** The reactions on offer; the hub refuses any other (`WatchRoom.ReactionEmoji`). */
export const reactionEmoji = ["😂", "🔥", "😮", "👏", "💀", "❤️"] as const;

/**
 * Discord's CSP only lets the Activity load from its proxy origin, so Discord CDN images go through the
 * `/discord-cdn` URL Mapping (`→ cdn.discordapp.com`) set on the Discord application.
 */
export function activityImageUrl(
  url: string | null | undefined,
): string | null {
  if (!url) return null;
  return url.replace(/^https:\/\/cdn\.discordapp\.com\//, "/discord-cdn/");
}

/**
 * Where playback should be now, in seconds. `clockOffsetMs` is server time minus local time, so a client
 * whose clock is off still lands where everyone else is.
 */
export function expectedPosition(
  playback: RoomPlayback,
  clockOffsetMs: number,
  nowMs = Date.now(),
): number {
  if (!playback.playing) return playback.positionSeconds;

  const elapsed =
    (nowMs + clockOffsetMs - Date.parse(playback.updatedAt)) / 1000;
  const position = playback.positionSeconds + Math.max(0, elapsed);
  const duration = playback.clip.durationSeconds;
  return duration > 0 ? Math.min(position, duration) : position;
}

export type DriftCorrection =
  | { readonly kind: "none" }
  | { readonly kind: "rate"; readonly playbackRate: number }
  | { readonly kind: "seek"; readonly to: number };

/**
 * How a follower closes the gap to `target`: leave small drift alone, nudge the playback rate for a
 * moderate gap (no visible jump), and seek when it is too far to catch up smoothly.
 */
export function correctDrift(current: number, target: number): DriftCorrection {
  const behind = target - current;
  const gap = Math.abs(behind);
  if (gap > 1) return { kind: "seek", to: target };
  if (gap > 0.15) {
    const nudge = Math.max(-0.1, Math.min(0.1, behind * 0.5));
    return { kind: "rate", playbackRate: 1 + nudge };
  }
  return { kind: "none" };
}
