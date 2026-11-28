import { Command, Component, UiSchema } from "@effect/ui";
import { Html } from "@effect/ui/html";
import { Effect, Schema } from "effect";
import { activityCopy } from "@/copy/activity";
import { commonCopy } from "@/copy/common";
import { ActivityRoom } from "./ActivityRoom";
import { ActivitySession } from "./domain";
import { BrandLogo } from "./icons";
import { ActivityBackend } from "./services";

export const ActivityAppModel = UiSchema.TaggedEnum({
  Connecting: {},
  Connected: { session: ActivitySession },
  Failed: { message: Schema.String },
});
export type ActivityAppModel = typeof ActivityAppModel.Type;

export const ActivityAppMessage = UiSchema.TaggedEnum({
  SucceededConnect: { session: ActivitySession },
  FailedConnect: { message: Schema.String },
  ClickedRetryConnect: {},
});
export type ActivityAppMessage = typeof ActivityAppMessage.Type;

export class ConnectActivity extends Command.Service<ConnectActivity>()(
  "activity/ConnectActivity",
  {
    success: ActivityAppMessage,
    mode: "switch",
  },
) {
  static readonly layer = this.toLayer(
    Effect.gen(function* () {
      const backend = yield* ActivityBackend;
      return () =>
        backend.connect.pipe(
          Effect.match({
            onSuccess: (session) =>
              ActivityAppMessage.SucceededConnect({ session }),
            onFailure: (message) =>
              ActivityAppMessage.FailedConnect({ message }),
          }),
        );
    }),
  );
}

/**
 * The watch room inside a Discord voice channel (ADR-0006): sign in through Discord, then join the room's
 * live connection. Built with Effect UI as an isolated vertical slice of Reelshelf's frontend.
 */
export const ActivityAppNoDeps = Html.component({
  name: "ActivityApp",
  model: ActivityAppModel,
  message: ActivityAppMessage,
}).make({
  init: ($) => $.set(ActivityAppModel.Connecting()).run(ConnectActivity.make()),
  update: {
    SucceededConnect: ($, { session }) =>
      $.set(ActivityAppModel.Connected({ session })),
    FailedConnect: ($, { message }) =>
      $.set(ActivityAppModel.Failed({ message })),
    ClickedRetryConnect: ($) =>
      $.set(ActivityAppModel.Connecting()).run(ConnectActivity.make()),
  },
  view: (h, model) =>
    h.main.class("rs-activity").children(
      h.header
        .class("rs-activity-header")
        .children(
          h.span.class("rs-brand").children(BrandLogo(h)),
          h.span.class("rs-activity-kicker").children(activityCopy.kicker),
        ),
      ActivityAppModel.match(model, {
        Connecting: () =>
          h.section
            .class("rs-public-state")
            .attr("aria-live", "polite")
            .children(
              h.span.class("rs-spinner").attr("aria-hidden", "true"),
              h.p(activityCopy.joining),
            ),
        Failed: ({ message }) =>
          h.section
            .class("rs-public-state")
            .attr("aria-live", "polite")
            .children(
              h.h1.class("rs-display rs-h2").children(message),
              h.button
                .class("rs-primary")
                .attr("type", "button")
                .on("click", ActivityAppMessage.ClickedRetryConnect())
                .children(commonCopy.tryAgain),
            ),
        Connected: ({ session }) =>
          ActivityRoom(h, {
            props: { session },
          }),
      }),
    ),
});

export const ActivityApp = ActivityAppNoDeps.pipe(
  Component.provide(ConnectActivity.layer),
);
