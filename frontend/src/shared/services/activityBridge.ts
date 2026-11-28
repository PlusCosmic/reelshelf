import { activityCopy } from "@/copy/activity";
import { toApiError } from "@/shared/services/apiError";
import {
  ActivityUnavailableError,
  connectToActivity,
  fetchOwnClips,
  fetchOwnGames,
} from "@/shared/services/discordActivity";
import {
  createWatchRoomConnection,
  isConnected,
  refreshRoomToken,
  type RoomReaction,
  type RoomStateView,
} from "@/shared/services/watchRoom";
import type {
  ActivityBridge,
  ActivityHubHandle,
  FetchOwnClipsOptions,
} from "@/components/Activity/services";

async function describeFailure(error: unknown): Promise<string> {
  if (error instanceof ActivityUnavailableError) return error.message;

  const apiError = await toApiError(error);
  if (apiError.status === 403) {
    return activityCopy.failure.notInInstance;
  }
  if (apiError.status === 503) return activityCopy.failure.switchedOff;
  return activityCopy.failure.couldNotJoin;
}

/**
 * Live Discord SDK + SignalR + OpenAPI bridge for the Effect UI Activity.
 * Lives outside `tsconfig.activity.json` so generated OpenAPI models do not need `exactOptionalPropertyTypes`.
 */
export function createLiveActivityBridge(): ActivityBridge {
  return {
    connect: async () => {
      const { session } = await connectToActivity();
      return {
        roomToken: session.roomToken,
        session: {
          participant: {
            discordUserId: session.participant.discordUserId,
            name: session.participant.name,
            avatarUrl: session.participant.avatarUrl ?? null,
            isMember: session.participant.isMember,
          },
          roomTokenExpiresAtMs: session.roomTokenExpiresAt.getTime(),
        },
      };
    },
    describeConnectFailure: describeFailure,
    fetchOwnGames: async (roomToken) => {
      const games = await fetchOwnGames(roomToken);
      return games.map((game) => ({
        id: game.id,
        name: game.name,
        clothColor: game.clothColor ?? null,
        clipCount: game.clipCount,
      }));
    },
    fetchOwnClips: async (roomToken, options: FetchOwnClipsOptions) => {
      const response = await fetchOwnClips(roomToken, {
        search: options.search,
        page: options.page,
        gameId: options.gameId,
        order: options.order,
        from: options.fromMs === null ? null : new Date(options.fromMs),
        to: options.toMs === null ? null : new Date(options.toMs),
      });
      return {
        hasMore: response.hasMore,
        clips: response.clips.map((clip) => ({
          clipId: clip.clipId,
          videoId: clip.videoId,
          title: clip.title,
          game: clip.game,
          durationSeconds: clip.durationSeconds,
          createdAtIso: clip.createdAt.toISOString(),
          ready: clip.ready,
          media: clip.media
            ? {
                host: clip.media.host,
                path: clip.media.path,
                type: clip.media.type ?? null,
                hasThumbnail: clip.media.hasThumbnail,
              }
            : null,
        })),
      };
    },
    refreshRoomToken: async (roomToken) => {
      const refreshed = await refreshRoomToken(roomToken);
      return {
        roomToken: refreshed.roomToken,
        expiresAtMs: refreshed.roomTokenExpiresAt.getTime(),
      };
    },
    createHub: (getToken): ActivityHubHandle => {
      const connection = createWatchRoomConnection(getToken);
      return {
        start: () => connection.start(),
        stop: () => connection.stop(),
        isConnected: () => isConnected(connection),
        invoke: (method, ...args) => connection.invoke(method, ...args),
        onRoomState: (handler) => {
          connection.on("RoomState", (state: RoomStateView) => handler(state));
        },
        onReaction: (handler) => {
          connection.on("Reaction", (reaction: RoomReaction) =>
            handler(reaction),
          );
        },
        onReconnecting: (handler) => {
          connection.onreconnecting(handler);
        },
        onReconnected: (handler) => {
          connection.onreconnected(handler);
        },
        onClose: (handler) => {
          connection.onclose(handler);
        },
      };
    },
  };
}
