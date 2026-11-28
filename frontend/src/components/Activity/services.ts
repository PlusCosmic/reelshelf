import { Context, Effect, Layer, Queue, Stream } from "effect";
import { activityCopy } from "@/copy/activity";
import {
  WatchRoomAction,
  WatchRoomEvent,
  type ActivityClipOrder,
  type ActivityClipsPage,
  type ActivityGame,
  type ActivitySession,
  type RoomReaction,
  type RoomState,
} from "./domain";
import {
  createRoomConnectionDriver,
  type RoomConnectionDriver,
} from "./roomConnection";

export interface FetchOwnClipsOptions {
  readonly search: string;
  readonly page: number;
  readonly gameId: string | null;
  readonly order: ActivityClipOrder;
  readonly fromMs: number | null;
  readonly toMs: number | null;
}

export interface ActivityHubHandle {
  readonly start: () => Promise<void>;
  readonly stop: () => Promise<void>;
  readonly isConnected: () => boolean;
  readonly invoke: (method: string, ...args: unknown[]) => Promise<unknown>;
  readonly onRoomState: (handler: (state: RoomState) => void) => void;
  readonly onReaction: (handler: (reaction: RoomReaction) => void) => void;
  readonly onReconnecting: (handler: () => void) => void;
  readonly onReconnected: (handler: () => void) => void;
  readonly onClose: (handler: () => void) => void;
}

export interface ConnectedActivityBridgeSession {
  readonly session: ActivitySession;
  readonly roomToken: string;
}

/**
 * Plain promise/callback boundary implemented outside `tsconfig.activity.json` so the generated OpenAPI
 * client stays isolated from `exactOptionalPropertyTypes`.
 */
export interface ActivityBridge {
  readonly connect: () => Promise<ConnectedActivityBridgeSession>;
  readonly describeConnectFailure: (error: unknown) => Promise<string>;
  readonly fetchOwnGames: (
    roomToken: string,
  ) => Promise<ReadonlyArray<ActivityGame>>;
  readonly fetchOwnClips: (
    roomToken: string,
    options: FetchOwnClipsOptions,
  ) => Promise<ActivityClipsPage>;
  readonly refreshRoomToken: (
    roomToken: string,
  ) => Promise<{ readonly roomToken: string; readonly expiresAtMs: number }>;
  readonly createHub: (getToken: () => string) => ActivityHubHandle;
}

/**
 * All I/O for the Discord Activity watch room: Discord SDK handshake, SignalR room connection,
 * and shelf clip/game reads using the live renewed room token.
 */
export class ActivityBackend extends Context.Service<
  ActivityBackend,
  {
    readonly connect: Effect.Effect<ActivitySession, string>;
    readonly fetchGames: Effect.Effect<ReadonlyArray<ActivityGame>, string>;
    readonly fetchClips: (
      options: FetchOwnClipsOptions,
    ) => Effect.Effect<ActivityClipsPage, string>;
    readonly roomEvents: (
      session: ActivitySession,
    ) => Stream.Stream<WatchRoomEvent>;
    readonly invoke: (action: WatchRoomAction) => Effect.Effect<void, string>;
    readonly retryConnection: Effect.Effect<void>;
    readonly clockOffsetMs: Effect.Effect<number>;
  }
>()("activity/ActivityBackend") {
  static readonly layerFromBridge = (bridge: ActivityBridge) =>
    Layer.sync(ActivityBackend, () => {
      let currentToken = "";
      let latestClockOffsetMs = 0;
      let activeHub: ActivityHubHandle | null = null;
      let activeDriver: RoomConnectionDriver | null = null;

      const connect: Effect.Effect<ActivitySession, string> = Effect.tryPromise(
        {
          try: async () => {
            const connected = await bridge.connect();
            currentToken = connected.roomToken;
            return connected.session;
          },
          catch: (error) => error,
        },
      ).pipe(
        Effect.catch((error) =>
          Effect.tryPromise({
            try: () => bridge.describeConnectFailure(error),
            catch: () => activityCopy.failure.couldNotJoin,
          }).pipe(Effect.flatMap((message) => Effect.fail(message))),
        ),
      );

      const fetchGames: Effect.Effect<
        ReadonlyArray<ActivityGame>,
        string
      > = Effect.tryPromise({
        try: () => bridge.fetchOwnGames(currentToken),
        catch: () => activityCopy.picker.failed,
      });

      const fetchClips = (
        options: FetchOwnClipsOptions,
      ): Effect.Effect<ActivityClipsPage, string> =>
        Effect.tryPromise({
          try: () => bridge.fetchOwnClips(currentToken, options),
          catch: () => activityCopy.picker.failed,
        });

      const roomEvents = (
        session: ActivitySession,
      ): Stream.Stream<WatchRoomEvent> =>
        Stream.callback<WatchRoomEvent>(
          Effect.fnUntraced(function* (queue) {
            let version = -1;
            const hub = bridge.createHub(() => currentToken);
            activeHub = hub;

            const driver = createRoomConnectionDriver({
              start: () => {
                // A new connection may join a room that restarted and counts from zero again.
                version = -1;
                return hub.start();
              },
              stop: () => hub.stop(),
              refreshToken: async () => {
                const refreshed = await bridge.refreshRoomToken(currentToken);
                currentToken = refreshed.roomToken;
                return new Date(refreshed.expiresAtMs);
              },
              expiresAt: new Date(session.roomTokenExpiresAtMs),
              onChange: (next) => {
                Queue.offerUnsafe(
                  queue,
                  WatchRoomEvent.StatusChanged({ status: next.kind }),
                );
              },
            });
            activeDriver = driver;

            hub.onRoomState((next) => {
              if (next.version <= version) return;
              version = next.version;
              latestClockOffsetMs = Date.parse(next.serverTime) - Date.now();
              Queue.offerUnsafe(
                queue,
                WatchRoomEvent.StateReceived({ state: next }),
              );
            });
            hub.onReaction((reaction) => {
              Queue.offerUnsafe(
                queue,
                WatchRoomEvent.ReactionReceived({ reaction }),
              );
            });
            hub.onReconnecting(() => driver.dispatch({ type: "lost" }));
            hub.onReconnected(() => {
              version = -1;
              driver.dispatch({ type: "reconnected" });
            });
            hub.onClose(() => driver.dispatch({ type: "closed" }));

            yield* Effect.acquireRelease(
              Effect.sync(() => {
                driver.begin();
              }),
              () =>
                Effect.sync(() => {
                  if (activeHub === hub) activeHub = null;
                  if (activeDriver === driver) activeDriver = null;
                  driver.dispose();
                }),
            );
          }),
        );

      const invoke = (action: WatchRoomAction): Effect.Effect<void, string> =>
        Effect.suspend(() => {
          const hub = activeHub;
          if (!hub || !hub.isConnected()) return Effect.void;
          const [method, args] = hubCallForAction(action);
          return Effect.tryPromise({
            try: () => hub.invoke(method, ...args).then(() => undefined),
            catch: (failure) =>
              failure instanceof Error
                ? failure.message.replace(/^.*HubException: /, "")
                : activityCopy.room.somethingWentWrong,
          });
        });

      const retryConnection: Effect.Effect<void> = Effect.sync(() => {
        activeDriver?.dispatch({ type: "retry" });
      });

      const clockOffsetMs: Effect.Effect<number> = Effect.sync(
        () => latestClockOffsetMs,
      );

      return ActivityBackend.of({
        connect,
        fetchGames,
        fetchClips,
        roomEvents,
        invoke,
        retryConnection,
        clockOffsetMs,
      });
    });
}

function hubCallForAction(
  action: WatchRoomAction,
): readonly [string, ReadonlyArray<unknown>] {
  const call = (
    method: string,
    ...args: ReadonlyArray<unknown>
  ): readonly [string, ReadonlyArray<unknown>] => [method, args];
  return WatchRoomAction.match(action, {
    React: ({ emoji }) => call("React", emoji),
    AddToQueue: ({ clipId }) => call("AddToQueue", clipId),
    RemoveFromQueue: ({ itemId }) => call("RemoveFromQueue", itemId),
    MoveInQueue: ({ itemId, toIndex }) => call("MoveInQueue", itemId, toIndex),
    LockQueue: ({ locked }) => call("LockQueue", locked),
    PlayNow: ({ itemId }) => call("PlayNow", itemId),
    Next: ({ currentItemId }) => call("Next", currentItemId),
    Play: ({ positionSeconds }) => call("Play", positionSeconds),
    Pause: ({ positionSeconds }) => call("Pause", positionSeconds),
    Seek: ({ positionSeconds }) => call("Seek", positionSeconds),
  });
}
