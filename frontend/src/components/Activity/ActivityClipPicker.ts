import { Command, Component, UiSchema } from "@effect/ui";
import { Html } from "@effect/ui/html";
import { Effect, Layer, Schema } from "effect";
import { AsyncResult } from "effect/reactivity";
import { activityCopy } from "@/copy/activity";
import {
  bookBinding,
  formatDuration,
  spineTitle,
} from "@/shared/utils/bookStyle";
import { activityThumbnailUrl } from "@/shared/utils/clipMediaUrls";
import {
  clipTime,
  dayRangeBounds,
  dayRangeLabel,
  groupClipsByDay,
} from "./clipDays";
import { ActivityClip, ActivityClipOrder, type ActivityGame } from "./domain";
import { OwnClipsQuery, OwnGamesQuery } from "./queries";

export const DebounceSearch = Command.make(
  "DebounceSearch",
  { args: { query: Schema.String }, mode: "switch" },
  ({ query }) =>
    Effect.sleep("300 millis").pipe(
      Effect.as(ActivityClipPickerMessage.SettledSearch({ query })),
    ),
);

export const ActivityClipPickerProps = Schema.Struct({
  queuedClipIds: Schema.Array(Schema.String),
  disabled: Schema.Boolean,
});
export type ActivityClipPickerProps = typeof ActivityClipPickerProps.Type;

export const ActivityClipPickerModel = Schema.Struct({
  search: Schema.String,
  query: Schema.String,
  gameId: Schema.NullOr(Schema.String),
  order: ActivityClipOrder,
  fromDay: Schema.String,
  toDay: Schema.String,
  datesOpen: Schema.Boolean,
});
export type ActivityClipPickerModel = typeof ActivityClipPickerModel.Type;

export const ActivityClipPickerMessage = UiSchema.TaggedEnum({
  UpdatedSearch: { search: Schema.String },
  SettledSearch: { query: Schema.String },
  SelectedGame: { gameId: Schema.NullOr(Schema.String) },
  SelectedOrder: { order: ActivityClipOrder },
  ToggledDates: {},
  UpdatedFromDay: { fromDay: Schema.String },
  UpdatedToDay: { toDay: Schema.String },
  ClickedClearDates: {},
  ClickedLoadMore: {},
  ClickedClip: { clip: ActivityClip },
});
export type ActivityClipPickerMessage = typeof ActivityClipPickerMessage.Type;

export const ActivityClipPickerEvents = UiSchema.TaggedEnum({
  Picked: { clip: ActivityClip },
});
export type ActivityClipPickerEvents = typeof ActivityClipPickerEvents.Type;

function localDayValue(date: Date) {
  const pad = (value: number) => String(value).padStart(2, "0");
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

export const ActivityClipPickerNoDeps = Html.component({
  name: "ActivityClipPicker",
  props: ActivityClipPickerProps,
  model: ActivityClipPickerModel,
  message: ActivityClipPickerMessage,
  events: ActivityClipPickerEvents,
  queries: {
    games: {
      query: OwnGamesQuery,
      args: () => ({}),
    },
    clips: {
      query: OwnClipsQuery,
      args: ({ model }) => {
        const range = dayRangeBounds(model.fromDay, model.toDay);
        return {
          search: model.query,
          gameId: model.gameId,
          order: model.order,
          fromMs: range.start?.getTime() ?? null,
          toMs: range.end?.getTime() ?? null,
        };
      },
    },
  },
}).make({
  init: () => ({
    search: "",
    query: "",
    gameId: null,
    order: "newest",
    fromDay: "",
    toDay: "",
    datesOpen: false,
  }),
  update: {
    UpdatedSearch: ($, { search }) =>
      $.evolve({ search }).run(DebounceSearch.make({ query: search.trim() })),
    SettledSearch: ($, { query }) => $.evolve({ query }),
    SelectedGame: ($, { gameId }) => $.evolve({ gameId }),
    SelectedOrder: ($, { order }) => $.evolve({ order }),
    ToggledDates: ($) => $.evolve({ datesOpen: (open) => !open }),
    UpdatedFromDay: ($, { fromDay }) => $.evolve({ fromDay }),
    UpdatedToDay: ($, { toDay }) => $.evolve({ toDay }),
    ClickedClearDates: ($) => $.evolve({ fromDay: "", toDay: "" }),
    ClickedLoadMore: ($) => $.loadMore("clips"),
    ClickedClip: ($, { clip }) =>
      $.emit(ActivityClipPickerEvents.Picked({ clip })),
  },
  view: (h, model) => {
    const games: ReadonlyArray<ActivityGame> = AsyncResult.isSuccess(
      h.queries.games,
    )
      ? h.queries.games.value
      : [];
    const clipsResult = h.queries.clips;
    const queuedSet = new Set(h.props.queuedClipIds);
    const now = new Date();
    const today = localDayValue(now);
    const rangeLabel = dayRangeLabel(model.fromDay, model.toDay, now);
    const selectedGame = games.find((game) => game.id === model.gameId) ?? null;

    const clips = AsyncResult.isSuccess(clipsResult)
      ? clipsResult.value.items
      : [];
    const replacing =
      AsyncResult.isInitial(clipsResult) ||
      (AsyncResult.isSuccess(clipsResult) && clipsResult.waiting);
    const moreState = AsyncResult.isSuccess(clipsResult)
      ? clipsResult.value.more
      : null;
    const failed =
      AsyncResult.isFailure(clipsResult) || moreState?._tag === "Failed";
    const loadingMore = moreState?._tag === "Loading";
    const hasMore =
      moreState?._tag === "Available" || moreState?._tag === "Failed";
    const settled =
      AsyncResult.isSuccess(clipsResult) && !clipsResult.waiting && !failed;

    const days = groupClipsByDay(
      clips.map((clip) => ({
        ...clip,
        createdAt: new Date(clip.createdAtIso),
      })),
      now,
    );

    return h.section.class("rs-activity-picker").children(
      h.div.class("rs-activity-picker-head").children(
        h.h2.class("rs-activity-kicker").children(activityCopy.picker.title),
        h.label.class("ui-search").children(
          h.input
            .attrs({
              type: "search",
              placeholder: activityCopy.picker.search,
              "aria-label": activityCopy.picker.search,
            })
            .value(model.search)
            .on("input", ({ value }) =>
              ActivityClipPickerMessage.UpdatedSearch({ search: value }),
            ),
        ),
      ),
      games.length > 1 &&
        ActivityShelf(h, {
          games,
          selectedId: model.gameId,
          onSelect: (gameId) =>
            ActivityClipPickerMessage.SelectedGame({ gameId }),
        }),
      h.div.class("rs-activity-picker-bar").children(
        h.p
          .class("rs-activity-picker-game")
          .children(selectedGame?.name ?? activityCopy.picker.allGames),
        h.div.class("rs-activity-picker-tools").children(
          h.button
            .class("rs-activity-dates-toggle")
            .attrs({
              type: "button",
              "aria-expanded": String(model.datesOpen),
              "aria-controls": "rs-activity-dates",
              "aria-label": rangeLabel
                ? `${activityCopy.picker.dates.toggleLabel}: ${rangeLabel}`
                : activityCopy.picker.dates.toggleLabel,
              "data-active": rangeLabel ? "true" : undefined,
            })
            .on("click", ActivityClipPickerMessage.ToggledDates())
            .children(rangeLabel ?? activityCopy.picker.dates.toggle),
          h.div
            .class("rs-activity-sort")
            .attrs({ role: "group", "aria-label": activityCopy.picker.sort })
            .children(
              (["newest", "oldest"] as const).map((option) =>
                h.button
                  .key(option)
                  .class("rs-activity-sort-option")
                  .attrs({
                    type: "button",
                    "aria-pressed": String(model.order === option),
                  })
                  .on(
                    "click",
                    ActivityClipPickerMessage.SelectedOrder({ order: option }),
                  )
                  .children(activityCopy.picker[option]),
              ),
            ),
        ),
      ),
      model.datesOpen &&
        h.div
          .id("rs-activity-dates")
          .class("rs-activity-dates")
          .attrs({
            role: "group",
            "aria-label": activityCopy.picker.dates.toggleLabel,
          })
          .children(
            h.label.class("rs-activity-date").children(
              h.span(activityCopy.picker.dates.from),
              h.input
                .attrs({
                  type: "date",
                  max: model.toDay || today,
                })
                .value(model.fromDay)
                .on("change", ({ value }) =>
                  ActivityClipPickerMessage.UpdatedFromDay({ fromDay: value }),
                ),
            ),
            h.label.class("rs-activity-date").children(
              h.span(activityCopy.picker.dates.to),
              h.input
                .attrs({
                  type: "date",
                  min: model.fromDay || undefined,
                  max: today,
                })
                .value(model.toDay)
                .on("change", ({ value }) =>
                  ActivityClipPickerMessage.UpdatedToDay({ toDay: value }),
                ),
            ),
            (model.fromDay || model.toDay) &&
              h.button
                .class("rs-activity-sort-option")
                .attr("type", "button")
                .on("click", ActivityClipPickerMessage.ClickedClearDates())
                .children(activityCopy.picker.dates.clear),
          ),
      failed &&
        h.p.class("rs-activity-role").children(activityCopy.picker.failed),
      settled &&
        clips.length === 0 &&
        h.p
          .class("rs-activity-role")
          .children(
            model.query
              ? activityCopy.picker.noMatch
              : rangeLabel
                ? activityCopy.picker.noneInRange
                : activityCopy.picker.empty,
          ),
      h.div
        .class("rs-activity-days")
        .attr("aria-busy", String(replacing))
        .children(
          days.map((day) =>
            h.section
              .key(day.key)
              .class("rs-activity-day")
              .children(
                h.h3.class("rs-activity-day-label").children(day.label),
                h.ul.class("rs-activity-clips").children(
                  day.clips.map((clip) =>
                    h.li.key(clip.clipId).children(
                      PickerRow(h, {
                        clip,
                        createdAt: clip.createdAt,
                        queued: queuedSet.has(clip.clipId),
                        showGame: model.gameId === null,
                        disabled: h.props.disabled,
                        onPick: ActivityClipPickerMessage.ClickedClip({
                          clip: {
                            clipId: clip.clipId,
                            videoId: clip.videoId,
                            title: clip.title,
                            game: clip.game,
                            durationSeconds: clip.durationSeconds,
                            createdAtIso: clip.createdAtIso,
                            ready: clip.ready,
                            media: clip.media,
                          },
                        }),
                      }),
                    ),
                  ),
                ),
              ),
          ),
        ),
      (loadingMore && !replacing) || (replacing && clips.length === 0)
        ? h.span
            .class("rs-spinner")
            .attr("aria-label", activityCopy.picker.loading)
        : !replacing && hasMore
          ? h.button
              .class("rs-primary")
              .attr("type", "button")
              .on("click", ActivityClipPickerMessage.ClickedLoadMore())
              .children(activityCopy.picker.loadMore)
          : false,
    );
  },
});

export const ActivityClipPicker = ActivityClipPickerNoDeps.pipe(
  Component.provide(Layer.merge(OwnGamesQuery.layer, OwnClipsQuery.layer)),
);

const PickerRow = <M>(
  h: Html.H<M>,
  options: {
    readonly clip: ActivityClip;
    readonly createdAt: Date;
    readonly queued: boolean;
    readonly showGame: boolean;
    readonly disabled: boolean;
    readonly onPick: M;
  },
) => {
  const { clip, createdAt, queued, showGame, disabled, onPick } = options;
  const thumbnail = clip.media ? activityThumbnailUrl(clip.media) : null;
  return h.button
    .class("rs-activity-clip")
    .attrs({
      type: "button",
      "aria-current": queued ? "true" : undefined,
      "aria-label": activityCopy.picker.add(clip.title),
    })
    .disabled(disabled || !clip.ready || queued)
    .on("click", onPick)
    .children(
      thumbnail
        ? h.img.attrs({ src: thumbnail, alt: "", loading: "lazy" })
        : h.span.class("rs-activity-clip-placeholder"),
      h.span
        .class("rs-activity-clip-text")
        .children(
          h.span.class("rs-activity-clip-title").children(clip.title),
          h.span
            .class("rs-activity-clip-meta")
            .children(
              queued
                ? activityCopy.picker.inQueue
                : clip.ready
                  ? [
                      showGame ? clip.game : null,
                      formatDuration(clip.durationSeconds),
                      clipTime(createdAt),
                    ]
                      .filter(Boolean)
                      .join(" · ")
                  : activityCopy.picker.encoding,
            ),
        ),
    );
};

const ActivityShelf = <M>(
  h: Html.H<M>,
  options: {
    readonly games: ReadonlyArray<ActivityGame>;
    readonly selectedId: string | null;
    readonly onSelect: (gameId: string | null) => M;
  },
) => {
  const { games, selectedId, onSelect } = options;
  const total = games.reduce((sum, game) => sum + game.clipCount, 0);
  return h.ul
    .class("rs-activity-shelf")
    .attr("aria-label", activityCopy.picker.games)
    .children(
      h.li.key("__all__").children(
        Spine(h, {
          className: "rs-activity-spine all",
          name: activityCopy.picker.allGames,
          count: total,
          selected: selectedId === null,
          onSelect: onSelect(null),
        }),
      ),
      ...games.map((game) => {
        const binding = bookBinding(game);
        return h.li.key(game.id).children(
          Spine(h, {
            className: `rs-activity-spine${binding.light ? " light" : ""}`,
            cloth: binding.cloth,
            ink: binding.ink,
            name: game.name,
            count: game.clipCount,
            selected: selectedId === game.id,
            onSelect: onSelect(game.id),
          }),
        );
      }),
    );
};

const Spine = <M>(
  h: Html.H<M>,
  options: {
    readonly className: string;
    readonly cloth?: string;
    readonly ink?: string;
    readonly name: string;
    readonly count: number;
    readonly selected: boolean;
    readonly onSelect: M;
  },
) => {
  const { series, title } = spineTitle(options.name);
  const button = h.button
    .class(options.className)
    .attrs({
      type: "button",
      "aria-pressed": String(options.selected),
      "aria-label": activityCopy.picker.spine(options.name, options.count),
    })
    .on("click", options.onSelect);

  const styled =
    options.cloth && options.ink
      ? button.style({ "--cloth": options.cloth, "--ink": options.ink })
      : button;

  return styled.children(
    h.span
      .class("rs-activity-spine-title")
      .attr("aria-hidden", "true")
      .children(
        series !== null &&
          h.span.class("rs-activity-spine-series").children(series),
        h.span.class("rs-activity-spine-name").children(title),
      ),
    h.span
      .class("rs-activity-spine-count")
      .attr("aria-hidden", "true")
      .children(String(options.count)),
  );
};
