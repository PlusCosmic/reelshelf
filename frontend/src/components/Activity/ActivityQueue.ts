import type { Html } from "@effect/ui/html";
import { activityCopy } from "@/copy/activity";
import { formatDuration } from "@/shared/utils/bookStyle";
import type { QueueItem } from "./domain";
import {
  ArrowDownIcon,
  ArrowUpIcon,
  LockIcon,
  LockOpenIcon,
  PlayerPlayIcon,
  XIcon,
} from "./icons";

export interface ActivityQueueHandlers<M> {
  readonly onLockToggle: (locked: boolean) => M;
  readonly onPlayNow: (itemId: string) => M;
  readonly onMove: (itemId: string, toIndex: number) => M;
  readonly onRemove: (itemId: string) => M;
}

/**
 * What plays next. Everyone sees the queue; the host reorders, plays, removes and locks it, and a member can
 * remove their own clips.
 */
export const ActivityQueue = <M>(
  h: Html.H<M>,
  options: {
    readonly queue: ReadonlyArray<QueueItem>;
    readonly locked: boolean;
    readonly live: boolean;
    readonly isHost: boolean;
    readonly viewerDiscordUserId: string;
    readonly handlers: ActivityQueueHandlers<M>;
  },
) => {
  const { queue, locked, live, isHost, viewerDiscordUserId, handlers } =
    options;

  return h.section.class("rs-activity-queue").children(
    h.div.class("rs-activity-picker-head").children(
      h.h2
        .class("rs-activity-kicker")
        .children(
          `${activityCopy.queue.upNext}${locked ? activityCopy.queue.locked : ""}`,
        ),
      isHost &&
        h.button
          .class("rs-small-button")
          .attrs({
            type: "button",
            "aria-pressed": String(locked),
          })
          .disabled(!live)
          .on("click", handlers.onLockToggle(!locked))
          .children(
            locked ? LockOpenIcon(h, 14) : LockIcon(h, 14),
            locked ? activityCopy.queue.unlock : activityCopy.queue.lock,
          ),
    ),
    queue.length === 0
      ? h.p.class("rs-activity-role").children(activityCopy.queue.empty)
      : h.ol.class("rs-activity-queue-list").children(
          queue.map((item, index) => {
            const canRemove =
              isHost || item.ownerDiscordUserId === viewerDiscordUserId;
            return h.li.key(item.itemId).children(
              h.div
                .class("rs-activity-queue-text")
                .children(
                  h.span.class("rs-activity-clip-title").children(item.title),
                  h.span
                    .class("rs-activity-clip-meta")
                    .children(
                      [
                        item.game,
                        activityCopy.queue.ownerShelf(item.ownerName),
                        formatDuration(item.durationSeconds),
                      ]
                        .filter(Boolean)
                        .join(" · "),
                    ),
                ),
              h.div.class("rs-activity-queue-actions").children(
                isHost &&
                  h.button
                    .class("rs-icon-button")
                    .attrs({
                      type: "button",
                      "aria-label": activityCopy.queue.playNow(item.title),
                    })
                    .disabled(!live)
                    .on("click", handlers.onPlayNow(item.itemId))
                    .children(PlayerPlayIcon(h, 16)),
                isHost &&
                  h.button
                    .class("rs-icon-button")
                    .attrs({
                      type: "button",
                      "aria-label": activityCopy.queue.moveUp(item.title),
                    })
                    .disabled(!live || index === 0)
                    .on("click", handlers.onMove(item.itemId, index - 1))
                    .children(ArrowUpIcon(h, 16)),
                isHost &&
                  h.button
                    .class("rs-icon-button")
                    .attrs({
                      type: "button",
                      "aria-label": activityCopy.queue.moveDown(item.title),
                    })
                    .disabled(!live || index === queue.length - 1)
                    .on("click", handlers.onMove(item.itemId, index + 1))
                    .children(ArrowDownIcon(h, 16)),
                canRemove &&
                  h.button
                    .class("rs-icon-button")
                    .attrs({
                      type: "button",
                      "aria-label": activityCopy.queue.remove(item.title),
                    })
                    .disabled(!live)
                    .on("click", handlers.onRemove(item.itemId))
                    .children(XIcon(h, 16)),
              ),
            );
          }),
        ),
  );
};
