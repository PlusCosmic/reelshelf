import { Command, Component, Mount, Subscription, UiSchema } from "@effect/ui";
import { Html, HtmlSubscription } from "@effect/ui/html";
import { Effect, Layer, Schema, Stream } from "effect";
import { activityCopy } from "@/copy/activity";
import { commonCopy } from "@/copy/common";
import { ActivityClipPicker } from "./ActivityClipPicker";
import { ActivityPlayer } from "./ActivityPlayer";
import { ActivityQueue } from "./ActivityQueue";
import {
  ActivityReactionBar,
  ActivityReactionLayer,
} from "./ActivityReactions";
import {
  ActivityParticipant,
  ActivitySession,
  FloatingReaction,
  RoomConnectionStatus,
  RoomState,
  WatchRoomAction,
  WatchRoomEvent,
} from "./domain";
import { MaximizeIcon, MinimizeIcon, ParticipantAvatar } from "./icons";
import { ActivityBackend } from "./services";

/** How long a reaction stays on screen; matches the float animation in reelshelf.css. */
const reactionLifetime = "2600 millis";

/** More than this on screen at once and the oldest make way. */
const maxReactionsOnScreen = 30;

export const WaitBeforeExpiringReaction = Command.make(
  "WaitBeforeExpiringReaction",
  { args: { key: Schema.Number }, mode: "concurrent" },
  ({ key }) =>
    Effect.sleep(reactionLifetime).pipe(
      Effect.as(ActivityRoomMessage.ExpiredReaction({ key })),
    ),
);

export class InvokeRoomAction extends Command.Service<InvokeRoomAction>()(
  "activity/InvokeRoomAction",
  {
    args: { action: WatchRoomAction },
    error: Schema.String,
    mode: "concurrent",
  },
) {
  static readonly layer = this.toLayer(
    Effect.gen(function* () {
      const backend = yield* ActivityBackend;
      return ({ action }) => backend.invoke(action);
    }),
  );
}

export class RetryRoomConnection extends Command.Service<RetryRoomConnection>()(
  "activity/RetryRoomConnection",
  {},
) {
  static readonly layer = this.toLayer(
    Effect.gen(function* () {
      const backend = yield* ActivityBackend;
      return () => backend.retryConnection;
    }),
  );
}

/** Prevents the room underneath from scrolling while the expanded video covers it. */
export const LockDocumentScroll = Mount.make(
  "LockDocumentScroll",
  { args: { locked: Schema.Boolean } },
  (_node: HTMLElement, _initial, changes) =>
    Effect.gen(function* () {
      let previousOverflow: string | null = null;
      const setLocked = (locked: boolean) => {
        if (typeof document === "undefined") return;
        const root = document.documentElement;
        if (locked && previousOverflow === null) {
          previousOverflow = root.style.overflow;
          root.style.overflow = "hidden";
        } else if (!locked && previousOverflow !== null) {
          root.style.overflow = previousOverflow;
          previousOverflow = null;
        }
      };

      yield* Effect.addFinalizer(() => Effect.sync(() => setLocked(false)));
      yield* Stream.runForEach(changes, ({ locked }) =>
        Effect.sync(() => setLocked(locked)),
      );
      return Component.noop;
    }),
);

export const ActivityRoomProps = Schema.Struct({
  session: ActivitySession,
});
export type ActivityRoomProps = typeof ActivityRoomProps.Type;

export const ActivityRoomModel = Schema.Struct({
  status: RoomConnectionStatus,
  state: Schema.NullOr(RoomState),
  error: Schema.NullOr(Schema.String),
  reactions: Schema.Array(FloatingReaction),
  nextReactionKey: Schema.Number,
  expanded: Schema.Boolean,
});
export type ActivityRoomModel = typeof ActivityRoomModel.Type;

export const ActivityRoomMessage = UiSchema.TaggedEnum({
  ReceivedRoomEvent: { event: WatchRoomEvent },
  ExpiredReaction: { key: Schema.Number },
  ClickedRetryConnection: {},
  ClickedToggleExpanded: {},
  PressedEscape: {},
  RequestedAction: { action: WatchRoomAction },
  FailedRoomAction: { message: Schema.String },
});
export type ActivityRoomMessage = typeof ActivityRoomMessage.Type;

function invokeAction(action: WatchRoomAction) {
  return InvokeRoomAction.make({ action }).pipe(
    Command.match({
      onSuccess: () => Component.noop,
      onFailure: (message) => ActivityRoomMessage.FailedRoomAction({ message }),
    }),
  );
}

export const ActivityRoomNoDeps = Html.component({
  name: "ActivityRoom",
  props: ActivityRoomProps,
  model: ActivityRoomModel,
  message: ActivityRoomMessage,
}).make({
  init: () => ({
    status: "connecting",
    state: null,
    error: null,
    reactions: [],
    nextReactionKey: 0,
    expanded: false,
  }),
  update: {
    ReceivedRoomEvent: ($, { event }) =>
      WatchRoomEvent.match(event, {
        StatusChanged: ({ status }) => $.evolve({ status }),
        StateReceived: ({ state }) =>
          $.evolve({
            state,
            expanded: (expanded) =>
              state.playback === null ? false : expanded,
          }),
        ReactionReceived: ({ reaction }) => {
          const key = $.model.nextReactionKey;
          const nextReactions = [
            ...$.model.reactions,
            { ...reaction, key, lane: key % 8 },
          ].slice(-maxReactionsOnScreen);
          return $.evolve({
            reactions: nextReactions,
            nextReactionKey: key + 1,
          }).run(WaitBeforeExpiringReaction.make({ key }));
        },
      }),
    ExpiredReaction: ($, { key }) =>
      $.evolve({
        reactions: (items) => items.filter((item) => item.key !== key),
      }),
    ClickedRetryConnection: ($) => $.run(RetryRoomConnection.make()),
    ClickedToggleExpanded: ($) => $.evolve({ expanded: (value) => !value }),
    PressedEscape: ($) => $.evolve({ expanded: false }),
    RequestedAction: ($, { action }) =>
      $.model.status === "connected"
        ? $.evolve({ error: null }).run(invokeAction(action))
        : $.model,
    FailedRoomAction: ($, { message }) => $.evolve({ error: message }),
  },
  subscriptions: ({ model, props }) => [
    Subscription.make("room", props.session.participant.discordUserId, () =>
      Stream.unwrap(
        Effect.gen(function* () {
          const backend = yield* ActivityBackend;
          return backend
            .roomEvents(props.session)
            .pipe(
              Stream.map((event) =>
                ActivityRoomMessage.ReceivedRoomEvent({ event }),
              ),
            );
        }),
      ),
    ),
    model.expanded &&
      HtmlSubscription.onDocument("keydown", (event) =>
        event.key === "Escape"
          ? ActivityRoomMessage.PressedEscape()
          : undefined,
      ),
  ],
  view: (h, model) => {
    const { participant } = h.props.session;
    const live = model.status === "connected";
    const isHost = model.state?.hostDiscordUserId === participant.discordUserId;
    const playback = model.state?.playback ?? null;
    const host = model.state?.participants.find((person) => person.isHost);
    const queue = model.state?.queue ?? [];
    const canQueue =
      participant.isMember && (isHost || !model.state?.queueLocked);

    return h.section.class("rs-activity-room").children(
      RoomStatusBanner(h, {
        status: model.status,
        onRetry: ActivityRoomMessage.ClickedRetryConnection(),
      }),
      playback !== null &&
        h.div
          .class("rs-activity-now", model.expanded && "is-expanded")
          .onMount(LockDocumentScroll({ locked: model.expanded }))
          .children(
            ActivityPlayer(h, {
              props: { playback, isHost },
              slots: {
                overlay: [
                  ActivityReactionLayer(h, {
                    reactions: model.reactions,
                    itemId: playback.itemId,
                  }),
                  h.button
                    .class("rs-icon-button rs-activity-expand")
                    .attrs({
                      type: "button",
                      "aria-label": model.expanded
                        ? activityCopy.nowPlaying.exitFullView
                        : activityCopy.nowPlaying.fullView,
                      "aria-pressed": String(model.expanded),
                      title: model.expanded
                        ? activityCopy.nowPlaying.exitFullViewHint
                        : activityCopy.nowPlaying.fullView,
                    })
                    .on("click", ActivityRoomMessage.ClickedToggleExpanded())
                    .children(
                      model.expanded
                        ? MinimizeIcon(h, 18)
                        : MaximizeIcon(h, 18),
                    ),
                ],
              },
              onEmit: {
                RequestedPlay: ({ positionSeconds }) =>
                  ActivityRoomMessage.RequestedAction({
                    action: WatchRoomAction.Play({ positionSeconds }),
                  }),
                RequestedPause: ({ positionSeconds }) =>
                  ActivityRoomMessage.RequestedAction({
                    action: WatchRoomAction.Pause({ positionSeconds }),
                  }),
                RequestedSeek: ({ positionSeconds }) =>
                  ActivityRoomMessage.RequestedAction({
                    action: WatchRoomAction.Seek({ positionSeconds }),
                  }),
                RequestedEnded: ({ itemId }) =>
                  ActivityRoomMessage.RequestedAction({
                    action: WatchRoomAction.Next({ currentItemId: itemId }),
                  }),
              },
            }),
            h.div.class("rs-activity-now-details").children(
              h.div.children(
                h.h2
                  .class("rs-display rs-activity-now-title")
                  .children(playback.clip.title),
                h.p
                  .class("rs-activity-role")
                  .children(
                    [
                      playback.clip.game,
                      activityCopy.nowPlaying.fromShelf(
                        playback.clip.ownerName,
                      ),
                    ]
                      .filter(Boolean)
                      .join(" · "),
                  ),
              ),
              isHost &&
                h.button
                  .class("rs-primary")
                  .attr("type", "button")
                  .disabled(!live)
                  .on(
                    "click",
                    ActivityRoomMessage.RequestedAction({
                      action: WatchRoomAction.Next({
                        currentItemId: playback.itemId,
                      }),
                    }),
                  )
                  .children(
                    queue.length > 0
                      ? activityCopy.nowPlaying.skip
                      : activityCopy.nowPlaying.stop,
                  ),
            ),
            ActivityReactionBar(h, {
              disabled: !live,
              onReact: (emoji) =>
                ActivityRoomMessage.RequestedAction({
                  action: WatchRoomAction.React({ emoji }),
                }),
            }),
          ),
      model.error !== null &&
        h.p
          .class("rs-activity-banner")
          .attr("role", "alert")
          .children(model.error),
      h.div.class("rs-activity-you").children(
        ParticipantAvatar(h, {
          key: `you:${participant.discordUserId}`,
          props: {
            discordUserId: participant.discordUserId,
            name: participant.name,
            avatarUrl: participant.avatarUrl,
            size: 56,
          },
        }),
        h.div.children(
          h.h1.class("rs-display rs-h2").children(participant.name),
          h.p
            .class("rs-activity-role")
            .children(
              describeRole(
                isHost,
                model.state?.queueLocked ?? false,
                participant,
                host?.name,
              ),
            ),
        ),
      ),
      h.div.class("rs-activity-present").children(
        h.h2.class("rs-activity-kicker").children(activityCopy.room.present),
        h.ul.children(
          (model.state?.participants ?? []).map((person) =>
            h.li.key(person.discordUserId).children(
              ParticipantAvatar(h, {
                key: `present:${person.discordUserId}`,
                props: {
                  discordUserId: person.discordUserId,
                  name: person.name,
                  avatarUrl: person.avatarUrl,
                  size: 28,
                },
              }),
              h.span(person.name),
              person.isHost
                ? h.span
                    .class("rs-activity-tag")
                    .children(activityCopy.room.host)
                : !person.isMember
                  ? h.span
                      .class("rs-activity-tag is-quiet")
                      .children(activityCopy.room.guest)
                  : false,
            ),
          ),
        ),
      ),
      (playback !== null || queue.length > 0 || participant.isMember) &&
        ActivityQueue(h, {
          queue,
          locked: model.state?.queueLocked ?? false,
          live,
          isHost,
          viewerDiscordUserId: participant.discordUserId,
          handlers: {
            onLockToggle: (locked) =>
              ActivityRoomMessage.RequestedAction({
                action: WatchRoomAction.LockQueue({ locked }),
              }),
            onPlayNow: (itemId) =>
              ActivityRoomMessage.RequestedAction({
                action: WatchRoomAction.PlayNow({ itemId }),
              }),
            onMove: (itemId, toIndex) =>
              ActivityRoomMessage.RequestedAction({
                action: WatchRoomAction.MoveInQueue({ itemId, toIndex }),
              }),
            onRemove: (itemId) =>
              ActivityRoomMessage.RequestedAction({
                action: WatchRoomAction.RemoveFromQueue({ itemId }),
              }),
          },
        }),
      canQueue &&
        ActivityClipPicker(h, {
          props: {
            disabled: !live,
            queuedClipIds: queue.map((item) => item.clipId),
          },
          onEmit: {
            Picked: ({ clip }) =>
              ActivityRoomMessage.RequestedAction({
                action: WatchRoomAction.AddToQueue({ clipId: clip.clipId }),
              }),
          },
        }),
    );
  },
});

export const ActivityRoom = ActivityRoomNoDeps.pipe(
  Component.provide(
    Layer.merge(InvokeRoomAction.layer, RetryRoomConnection.layer),
  ),
);

const RoomStatusBanner = <M>(
  h: Html.H<M>,
  options: {
    readonly status: RoomConnectionStatus;
    readonly onRetry: M;
  },
) => {
  switch (options.status) {
    case "connected":
      return false;
    case "connecting":
    case "reconnecting":
      return h.p
        .class("rs-activity-banner")
        .attr("aria-live", "polite")
        .children(
          options.status === "connecting"
            ? activityCopy.room.connecting
            : activityCopy.room.reconnecting,
        );
    case "failed":
      return h.div
        .class("rs-activity-banner has-action")
        .attr("role", "alert")
        .children(
          h.p(activityCopy.room.couldNotConnect),
          h.button
            .class("rs-primary")
            .attr("type", "button")
            .on("click", options.onRetry)
            .children(commonCopy.tryAgain),
        );
    case "expired":
      return h.p
        .class("rs-activity-banner")
        .attr("role", "alert")
        .children(activityCopy.room.expired);
  }
};

function describeRole(
  isHost: boolean,
  queueLocked: boolean,
  participant: ActivityParticipant,
  hostName: string | undefined,
): string {
  if (isHost) {
    return activityCopy.role.hosting;
  }
  const hosting = hostName
    ? activityCopy.role.hostIs(hostName)
    : activityCopy.role.noHost;
  if (!participant.isMember) {
    return activityCopy.role.guest(hosting);
  }
  return queueLocked
    ? activityCopy.role.locked(hosting)
    : activityCopy.role.member(hosting);
}
