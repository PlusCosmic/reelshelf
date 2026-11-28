import { UiSchema } from "@effect/ui";
import { Html } from "@effect/ui/html";
import { Schema } from "effect";
import { commonCopy } from "@/copy/common";
import { defaultCloth } from "@/shared/utils/bookStyle";
import { activityImageUrl } from "./domain";

const strokeIcon = <M>(
  h: Html.H<M>,
  size: number,
  paths: ReadonlyArray<string>,
) =>
  h.svg
    .attrs({
      viewBox: "0 0 24 24",
      width: String(size),
      height: String(size),
      fill: "none",
      stroke: "currentColor",
      "stroke-width": "2",
      "stroke-linecap": "round",
      "stroke-linejoin": "round",
      "aria-hidden": "true",
    })
    .children(...paths.map((d) => h.path.attr("d", d)));

export const MaximizeIcon = <M>(h: Html.H<M>, size = 18) =>
  strokeIcon(h, size, [
    "M4 8v-2a2 2 0 0 1 2 -2h2",
    "M4 16v2a2 2 0 0 0 2 2h2",
    "M16 4h2a2 2 0 0 1 2 2v2",
    "M16 20h2a2 2 0 0 0 2 -2v-2",
  ]);

export const MinimizeIcon = <M>(h: Html.H<M>, size = 18) =>
  strokeIcon(h, size, [
    "M15 19v-2a2 2 0 0 1 2 -2h2",
    "M15 5v2a2 2 0 0 0 2 2h2",
    "M5 15h2a2 2 0 0 1 2 2v2",
    "M5 9h2a2 2 0 0 0 2 -2v-2",
  ]);

export const ArrowDownIcon = <M>(h: Html.H<M>, size = 16) =>
  strokeIcon(h, size, ["M12 5l0 14", "M18 13l-6 6", "M6 13l6 6"]);

export const ArrowUpIcon = <M>(h: Html.H<M>, size = 16) =>
  strokeIcon(h, size, ["M12 5l0 14", "M18 11l-6 -6", "M6 11l6 -6"]);

export const LockIcon = <M>(h: Html.H<M>, size = 14) =>
  strokeIcon(h, size, [
    "M5 13a2 2 0 0 1 2 -2h10a2 2 0 0 1 2 2v6a2 2 0 0 1 -2 2h-10a2 2 0 0 1 -2 -2v-6",
    "M11 16a1 1 0 1 0 2 0a1 1 0 0 0 -2 0",
    "M8 11v-4a4 4 0 1 1 8 0v4",
  ]);

export const LockOpenIcon = <M>(h: Html.H<M>, size = 14) =>
  strokeIcon(h, size, [
    "M5 13a2 2 0 0 1 2 -2h10a2 2 0 0 1 2 2v6a2 2 0 0 1 -2 2h-10a2 2 0 0 1 -2 -2l0 -6",
    "M11 16a1 1 0 1 0 2 0a1 1 0 1 0 -2 0",
    "M8 11v-5a4 4 0 0 1 8 0",
  ]);

export const PlayerPlayIcon = <M>(h: Html.H<M>, size = 16) =>
  strokeIcon(h, size, ["M7 4v16l13 -8l-13 -8"]);

export const XIcon = <M>(h: Html.H<M>, size = 16) =>
  strokeIcon(h, size, ["M18 6l-12 12", "M6 6l12 12"]);

export const VolumeIcon = <M>(h: Html.H<M>, size = 18) =>
  strokeIcon(h, size, [
    "M15 8a5 5 0 0 1 0 8",
    "M17.7 5a9 9 0 0 1 0 14",
    "M6 15h-2a1 1 0 0 1 -1 -1v-4a1 1 0 0 1 1 -1h2l3.5 -4.5a.8 .8 0 0 1 1.5 .5v14a.8 .8 0 0 1 -1.5 .5l-3.5 -4.5",
  ]);

export const Volume2Icon = <M>(h: Html.H<M>, size = 18) =>
  strokeIcon(h, size, [
    "M15 8a5 5 0 0 1 0 8",
    "M6 15h-2a1 1 0 0 1 -1 -1v-4a1 1 0 0 1 1 -1h2l3.5 -4.5a.8 .8 0 0 1 1.5 .5v14a.8 .8 0 0 1 -1.5 .5l-3.5 -4.5",
  ]);

export const VolumeOffIcon = <M>(h: Html.H<M>, size = 18) =>
  strokeIcon(h, size, [
    "M15 8a5 5 0 0 1 1.912 4.934m-1.377 2.602a5 5 0 0 1 -.535 .464",
    "M17.7 5a9 9 0 0 1 2.362 11.086m-1.676 2.299a9 9 0 0 1 -.686 .615",
    "M9.069 5.054l.431 -.554a.8 .8 0 0 1 1.5 .5v2m0 4v8a.8 .8 0 0 1 -1.5 .5l-3.5 -4.5h-2a1 1 0 0 1 -1 -1v-4a1 1 0 0 1 1 -1h2l1.294 -1.664",
    "M3 3l18 18",
  ]);

/** The Reelshelf tile beside the wordmark, matching `BrandLogo.tsx`. */
export const BrandLogo = <M>(h: Html.H<M>, wordmark = true) =>
  h.span
    .class("rs-brand-logo")
    .attr("aria-hidden", "true")
    .children(
      h.svg
        .class("rs-brand-logo-mark")
        .attr("viewBox", "0 0 512 512")
        .children(
          h.rect.class("tile").attrs({ width: "512", height: "512", rx: "44" }),
          h.rect.class("book-dark").attrs({
            x: "98",
            y: "156",
            width: "92",
            height: "228",
            rx: "12",
          }),
          h.rect
            .class("band")
            .attrs({ x: "98", y: "188", width: "92", height: "8" }),
          h.rect
            .class("band")
            .attrs({ x: "98", y: "216", width: "92", height: "8" }),
          h.rect
            .class("band")
            .attrs({ x: "98", y: "350", width: "92", height: "8" }),
          h.rect.class("book-light").attrs({
            x: "206",
            y: "108",
            width: "92",
            height: "276",
            rx: "12",
          }),
          h.rect
            .class("band")
            .attrs({ x: "206", y: "140", width: "92", height: "8" }),
          h.rect
            .class("band")
            .attrs({ x: "206", y: "168", width: "92", height: "8" }),
          h.rect
            .class("band")
            .attrs({ x: "206", y: "350", width: "92", height: "8" }),
          h.g.attr("transform", "translate(373 271) rotate(-11.3)").children(
            h.rect.class("book-dark").attrs({
              x: "-40",
              y: "-106",
              width: "80",
              height: "212",
              rx: "12",
            }),
            h.rect
              .class("band")
              .attrs({ x: "-40", y: "-70", width: "80", height: "8" }),
            h.rect
              .class("band")
              .attrs({ x: "-40", y: "-42", width: "80", height: "8" }),
          ),
          h.rect.class("shelf").attrs({
            x: "58",
            y: "394",
            width: "394",
            height: "34",
            rx: "17",
          }),
        ),
      wordmark && h.span.class("rs-brand-logo-word").children(commonCopy.brand),
    );

const ParticipantAvatarProps = Schema.Struct({
  discordUserId: Schema.String,
  name: Schema.String,
  avatarUrl: Schema.NullOr(Schema.String),
  size: Schema.Number,
});

const ParticipantAvatarMessage = UiSchema.TaggedEnum({
  FailedImage: { src: Schema.String },
});

function initialsFor(name: string): string {
  const letters = name
    .split(/\s+/)
    .filter(Boolean)
    .slice(0, 2)
    .map((part) => part[0]?.toUpperCase() ?? "")
    .join("");
  return letters || "?";
}

/** Discord picture when there is one and it loads, else their initials on their cloth colour. */
export const ParticipantAvatar = Html.component({
  name: "ParticipantAvatar",
  props: ParticipantAvatarProps,
  model: Schema.Struct({ failedSrc: Schema.NullOr(Schema.String) }),
  message: ParticipantAvatarMessage,
}).make({
  init: () => ({ failedSrc: null }),
  update: {
    FailedImage: ($, { src }) => $.evolve({ failedSrc: src }),
  },
  view: (h, model) => {
    const src = activityImageUrl(h.props.avatarUrl);
    const showImage = src !== null && model.failedSrc !== src;
    return h.span
      .class("ui-avatar")
      .style({
        "--size": `${h.props.size}px`,
        background: defaultCloth(h.props.discordUserId),
      })
      .children(
        showImage
          ? h.img
              .attrs({ src, alt: h.props.name })
              .on("error", ParticipantAvatarMessage.FailedImage({ src }))
          : initialsFor(h.props.name),
      );
  },
});
