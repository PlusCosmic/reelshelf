import {
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
  type HubConnection,
} from "@microsoft/signalr";
import type { RoomTokenResponse } from "@/api-client";
import type { ActivityMediaRef } from "@/shared/utils/clipMediaUrls";
import { createDiscordActivityApi } from "./apiClients";

// The hub speaks SignalR's camelCase JSON (see WatchRoomHub), so these mirror the C# records by hand.
export type NowPlaying = {
  clipId: string;
  videoId: string;
  title: string;
  game: string;
  ownerName: string;
  durationSeconds: number;
  /** Where the video is, for the Activity's URL Mappings (`ActivityMedia`). */
  media: ActivityMediaRef;
};

export type RoomPlayback = {
  /** This play of the clip; a clip queued again later is a new item. */
  itemId: string;
  clip: NowPlaying;
  ownerDiscordUserId: string;
  playing: boolean;
  positionSeconds: number;
  /** Server time when `positionSeconds` was recorded. */
  updatedAt: string;
};

export type RoomParticipantView = {
  discordUserId: string;
  name: string;
  avatarUrl: string | null;
  isMember: boolean;
  isHost: boolean;
};

/** A queued clip. It has no video id: the stream is only handed out once the clip plays. */
export type QueueItemView = {
  itemId: string;
  clipId: string;
  title: string;
  game: string;
  ownerName: string;
  ownerDiscordUserId: string;
  durationSeconds: number;
};

export type RoomStateView = {
  version: number;
  hostDiscordUserId: string | null;
  participants: RoomParticipantView[];
  playback: RoomPlayback | null;
  queue: QueueItemView[];
  queueLocked: boolean;
  serverTime: string;
};

/** An emoji someone sent while a clip played; broadcast once, never kept. */
export type RoomReaction = {
  itemId: string;
  discordUserId: string;
  name: string;
  emoji: string;
};

export const watchRoomHubPath = "/api/activity/hub";

/**
 * A hub connection that keeps retrying: a deploy closes every connection, and the Activity should
 * rejoin its room (kept in Redis for a short grace) by itself rather than give up after four attempts.
 */
export function createWatchRoomConnection(
  getToken: () => string,
): HubConnection {
  return new HubConnectionBuilder()
    .withUrl(watchRoomHubPath, { accessTokenFactory: getToken })
    .withAutomaticReconnect({
      nextRetryDelayInMilliseconds: ({ previousRetryCount }) =>
        Math.min(30_000, 1_000 * 2 ** previousRetryCount),
    })
    .configureLogging(LogLevel.Warning)
    .build();
}

export function isConnected(connection: HubConnection): boolean {
  return connection.state === HubConnectionState.Connected;
}

export async function refreshRoomToken(
  roomToken: string,
): Promise<RoomTokenResponse> {
  return createDiscordActivityApi(roomToken).refreshActivityToken();
}
