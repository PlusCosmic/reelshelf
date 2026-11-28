import { Effect, Layer, PubSub, Stream } from "effect";
import {
  WatchRoomAction,
  WatchRoomEvent,
  type ActivityClip,
  type ActivityGame,
  type ActivityParticipant,
  type ActivitySession,
  type QueueItem,
  type RoomPlayback,
  type RoomState,
} from "./domain";
import { ActivityBackend, type FetchOwnClipsOptions } from "./services";

const DEMO_PAGE_SIZE = 4;

const demoGames: ReadonlyArray<ActivityGame> = [
  {
    id: "game-apex",
    name: "Apex Legends",
    clothColor: "#9e3b33",
    clipCount: 4,
  },
  {
    id: "game-cod",
    name: "Call of Duty: Warzone",
    clothColor: "#3e5948",
    clipCount: 2,
  },
  {
    id: "game-cs2",
    name: "Counter-Strike 2",
    clothColor: "#465578",
    clipCount: 2,
  },
];

function hoursAgoIso(hours: number): string {
  return new Date(Date.now() - hours * 3_600_000).toISOString();
}

function buildDemoClips(): ReadonlyArray<
  ActivityClip & { readonly gameId: string }
> {
  return [
    {
      clipId: "clip-1",
      videoId: "vid-1",
      title: "Final ring 1v3 Wingman clutch",
      game: "Apex Legends",
      gameId: "game-apex",
      durationSeconds: 34,
      createdAtIso: hoursAgoIso(1),
      ready: true,
      media: { host: "demo", path: "clip-1", type: null, hasThumbnail: false },
    },
    {
      clipId: "clip-2",
      videoId: "vid-2",
      title: "Kraber no-scope off the zip",
      game: "Apex Legends",
      gameId: "game-apex",
      durationSeconds: 18,
      createdAtIso: hoursAgoIso(3),
      ready: true,
      media: { host: "demo", path: "clip-2", type: null, hasThumbnail: false },
    },
    {
      clipId: "clip-3",
      videoId: "vid-3",
      title: "Mirage B-site ace on eco",
      game: "Counter-Strike 2",
      gameId: "game-cs2",
      durationSeconds: 42,
      createdAtIso: hoursAgoIso(26),
      ready: true,
      media: { host: "demo", path: "clip-3", type: null, hasThumbnail: false },
    },
    {
      clipId: "clip-4",
      videoId: "vid-4",
      title: "Rooftop heli snipe across Verdansk",
      game: "Call of Duty: Warzone",
      gameId: "game-cod",
      durationSeconds: 27,
      createdAtIso: hoursAgoIso(29),
      ready: true,
      media: { host: "demo", path: "clip-4", type: null, hasThumbnail: false },
    },
    {
      clipId: "clip-5",
      videoId: "vid-5",
      title: "Pathfinder grapple over the wall",
      game: "Apex Legends",
      gameId: "game-apex",
      durationSeconds: 22,
      createdAtIso: hoursAgoIso(52),
      ready: true,
      media: { host: "demo", path: "clip-5", type: null, hasThumbnail: false },
    },
    {
      clipId: "clip-6",
      videoId: "vid-6",
      title: "One-tap Deagle hold in mid",
      game: "Counter-Strike 2",
      gameId: "game-cs2",
      durationSeconds: 15,
      createdAtIso: hoursAgoIso(76),
      ready: true,
      media: { host: "demo", path: "clip-6", type: null, hasThumbnail: false },
    },
    {
      clipId: "clip-7",
      videoId: "vid-7",
      title: "Last squad wipe in the gas",
      game: "Call of Duty: Warzone",
      gameId: "game-cod",
      durationSeconds: 49,
      createdAtIso: hoursAgoIso(120),
      ready: true,
      media: { host: "demo", path: "clip-7", type: null, hasThumbnail: false },
    },
    {
      clipId: "clip-8",
      videoId: "vid-8",
      title: "Ranked hot-drop chaos (encoding)",
      game: "Apex Legends",
      gameId: "game-apex",
      durationSeconds: 31,
      createdAtIso: hoursAgoIso(0.2),
      ready: false,
      media: null,
    },
  ];
}

const demoYou: ActivityParticipant = {
  discordUserId: "discord-alice",
  name: "Alice",
  avatarUrl: null,
  isMember: true,
};

/**
 * In-memory `ActivityBackend` for `?activity-demo` in Vite dev so the Effect UI Activity and its
 * DevTools can be exercised in a normal browser without Discord or a running hub.
 */
export const ActivityDemoBackendLayer = Layer.effect(
  ActivityBackend,
  Effect.gen(function* () {
    const clips = buildDemoClips();
    const events = yield* PubSub.unbounded<WatchRoomEvent>();

    let nextItemNumber = 3;
    let version = 1;

    const toPlayback = (
      itemId: string,
      clip: ActivityClip,
      ownerName: string,
      ownerDiscordUserId: string,
    ): RoomPlayback => ({
      itemId,
      clip: {
        clipId: clip.clipId,
        videoId: clip.videoId,
        title: clip.title,
        game: clip.game,
        ownerName,
        durationSeconds: clip.durationSeconds,
        media: clip.media ?? {
          host: "demo",
          path: clip.clipId,
          type: null,
          hasThumbnail: false,
        },
      },
      ownerDiscordUserId,
      playing: true,
      positionSeconds: 4,
      updatedAt: new Date().toISOString(),
    });

    const toQueueItem = (
      itemId: string,
      clip: ActivityClip,
      ownerName: string,
      ownerDiscordUserId: string,
    ): QueueItem => ({
      itemId,
      clipId: clip.clipId,
      title: clip.title,
      game: clip.game,
      ownerName,
      ownerDiscordUserId,
      durationSeconds: clip.durationSeconds,
    });

    let roomState: RoomState = {
      version,
      hostDiscordUserId: demoYou.discordUserId,
      participants: [
        { ...demoYou, isHost: true },
        {
          discordUserId: "discord-ben",
          name: "Ben",
          avatarUrl: null,
          isMember: true,
          isHost: false,
        },
        {
          discordUserId: "discord-sam",
          name: "Sam",
          avatarUrl: null,
          isMember: false,
          isHost: false,
        },
      ],
      playback: toPlayback(
        "item-1",
        clips[0]!,
        demoYou.name,
        demoYou.discordUserId,
      ),
      queue: [
        toQueueItem("item-2", clips[2]!, "Ben", "discord-ben"),
        toQueueItem("item-3", clips[3]!, demoYou.name, demoYou.discordUserId),
      ],
      queueLocked: false,
      serverTime: new Date().toISOString(),
    };

    const publishState = (
      update: (current: RoomState) => Omit<RoomState, "version" | "serverTime">,
    ) =>
      Effect.gen(function* () {
        version += 1;
        roomState = {
          ...update(roomState),
          version,
          serverTime: new Date().toISOString(),
        };
        yield* PubSub.publish(
          events,
          WatchRoomEvent.StateReceived({ state: roomState }),
        );
      });

    const connect: Effect.Effect<ActivitySession, string> = Effect.sleep(
      "200 millis",
    ).pipe(
      Effect.as({
        participant: demoYou,
        roomTokenExpiresAtMs: Date.now() + 60 * 60_000,
      }),
    );

    const fetchGames = Effect.succeed(demoGames);

    const fetchClips = (options: FetchOwnClipsOptions) =>
      Effect.sleep("120 millis").pipe(
        Effect.map(() => {
          const needle = options.search.trim().toLowerCase();
          const filtered = clips
            .filter((clip) => {
              if (options.gameId && clip.gameId !== options.gameId)
                return false;
              if (
                needle &&
                !`${clip.title} ${clip.game}`.toLowerCase().includes(needle)
              ) {
                return false;
              }
              const createdMs = Date.parse(clip.createdAtIso);
              if (options.fromMs !== null && createdMs < options.fromMs)
                return false;
              if (options.toMs !== null && createdMs > options.toMs)
                return false;
              return true;
            })
            .sort((a, b) => {
              const delta =
                Date.parse(b.createdAtIso) - Date.parse(a.createdAtIso);
              return options.order === "newest" ? delta : -delta;
            });

          const start = (options.page - 1) * DEMO_PAGE_SIZE;
          const slice = filtered.slice(start, start + DEMO_PAGE_SIZE);
          return {
            clips: slice.map((entry) => ({
              clipId: entry.clipId,
              videoId: entry.videoId,
              title: entry.title,
              game: entry.game,
              durationSeconds: entry.durationSeconds,
              createdAtIso: entry.createdAtIso,
              ready: entry.ready,
              media: entry.media,
            })),
            hasMore: start + DEMO_PAGE_SIZE < filtered.length,
          };
        }),
      );

    const roomEvents = (): Stream.Stream<WatchRoomEvent> =>
      Stream.concat(
        Stream.fromIterable([
          WatchRoomEvent.StatusChanged({ status: "connected" }),
          WatchRoomEvent.StateReceived({ state: roomState }),
        ]),
        Stream.fromPubSub(events),
      );

    const invoke = (action: WatchRoomAction): Effect.Effect<void, string> =>
      WatchRoomAction.match(action, {
        React: ({ emoji }) =>
          roomState.playback
            ? PubSub.publish(
                events,
                WatchRoomEvent.ReactionReceived({
                  reaction: {
                    itemId: roomState.playback.itemId,
                    discordUserId: demoYou.discordUserId,
                    name: demoYou.name,
                    emoji,
                  },
                }),
              ).pipe(Effect.asVoid)
            : Effect.void,
        AddToQueue: ({ clipId }) => {
          const found = clips.find((clip) => clip.clipId === clipId);
          if (!found) return Effect.void;
          const itemId = `item-${++nextItemNumber}`;
          if (!roomState.playback) {
            return publishState((current) => ({
              ...current,
              playback: toPlayback(
                itemId,
                found,
                demoYou.name,
                demoYou.discordUserId,
              ),
            }));
          }
          return publishState((current) => ({
            ...current,
            queue: [
              ...current.queue,
              toQueueItem(itemId, found, demoYou.name, demoYou.discordUserId),
            ],
          }));
        },
        RemoveFromQueue: ({ itemId }) =>
          publishState((current) => ({
            ...current,
            queue: current.queue.filter((item) => item.itemId !== itemId),
          })),
        MoveInQueue: ({ itemId, toIndex }) =>
          publishState((current) => {
            const fromIndex = current.queue.findIndex(
              (item) => item.itemId === itemId,
            );
            if (fromIndex < 0) return current;
            const next = [...current.queue];
            const [moved] = next.splice(fromIndex, 1);
            if (!moved) return current;
            next.splice(Math.max(0, Math.min(toIndex, next.length)), 0, moved);
            return { ...current, queue: next };
          }),
        LockQueue: ({ locked }) =>
          publishState((current) => ({ ...current, queueLocked: locked })),
        PlayNow: ({ itemId }) =>
          publishState((current) => {
            const item = current.queue.find((entry) => entry.itemId === itemId);
            if (!item) return current;
            const found = clips.find((clip) => clip.clipId === item.clipId);
            if (!found) return current;
            return {
              ...current,
              playback: toPlayback(
                item.itemId,
                found,
                item.ownerName,
                item.ownerDiscordUserId,
              ),
              queue: current.queue.filter((entry) => entry.itemId !== itemId),
            };
          }),
        Next: ({ currentItemId }) =>
          publishState((current) => {
            if (
              currentItemId !== null &&
              current.playback?.itemId !== currentItemId
            ) {
              return current;
            }
            const [head, ...rest] = current.queue;
            if (!head) return { ...current, playback: null };
            const found = clips.find((clip) => clip.clipId === head.clipId);
            if (!found) return { ...current, playback: null, queue: rest };
            return {
              ...current,
              playback: toPlayback(
                head.itemId,
                found,
                head.ownerName,
                head.ownerDiscordUserId,
              ),
              queue: rest,
            };
          }),
        Play: ({ positionSeconds }) =>
          publishState((current) =>
            current.playback
              ? {
                  ...current,
                  playback: {
                    ...current.playback,
                    playing: true,
                    positionSeconds,
                    updatedAt: new Date().toISOString(),
                  },
                }
              : current,
          ),
        Pause: ({ positionSeconds }) =>
          publishState((current) =>
            current.playback
              ? {
                  ...current,
                  playback: {
                    ...current.playback,
                    playing: false,
                    positionSeconds,
                    updatedAt: new Date().toISOString(),
                  },
                }
              : current,
          ),
        Seek: ({ positionSeconds }) =>
          publishState((current) =>
            current.playback
              ? {
                  ...current,
                  playback: {
                    ...current.playback,
                    positionSeconds,
                    updatedAt: new Date().toISOString(),
                  },
                }
              : current,
          ),
      });

    return ActivityBackend.of({
      connect,
      fetchGames,
      fetchClips,
      roomEvents,
      invoke,
      retryConnection: Effect.void,
      clockOffsetMs: Effect.succeed(0),
    });
  }),
);
