import type { Html } from "@effect/ui/html";
import { activityCopy } from "@/copy/activity";
import { reactionEmoji, type FloatingReaction } from "./domain";

/** Reactions to the playing clip, floating up over the video with the sender's name. */
export const ActivityReactionLayer = <M>(
  h: Html.H<M>,
  options: {
    readonly reactions: ReadonlyArray<FloatingReaction>;
    readonly itemId: string;
  },
) =>
  h.div
    .class("rs-activity-reactions")
    .attr("aria-hidden", "true")
    .children(
      options.reactions
        .filter((reaction) => reaction.itemId === options.itemId)
        .map((reaction) =>
          h.span
            .key(String(reaction.key))
            .class("rs-activity-reaction")
            .style({ left: `${8 + reaction.lane * 11}%` })
            .children(
              h.span
                .class("rs-activity-reaction-emoji")
                .children(reaction.emoji),
              h.span.class("rs-activity-reaction-name").children(reaction.name),
            ),
        ),
    );

/** The emoji anyone in the room, guests included, can send while a clip plays. */
export const ActivityReactionBar = <M>(
  h: Html.H<M>,
  options: {
    readonly onReact: (emoji: string) => M;
    /** While the room isn't connected, when a reaction would go nowhere. */
    readonly disabled?: boolean;
  },
) =>
  h.div
    .class("rs-activity-reaction-bar")
    .attrs({ role: "group", "aria-label": activityCopy.reactions.label })
    .children(
      reactionEmoji.map((emoji) =>
        h.button
          .key(emoji)
          .class("rs-icon-button")
          .attrs({
            type: "button",
            "aria-label": activityCopy.reactions.react(emoji),
          })
          .disabled(options.disabled === true)
          .on("click", options.onReact(emoji))
          .children(emoji),
      ),
    );
