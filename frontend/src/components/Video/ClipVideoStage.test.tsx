// @vitest-environment jsdom
import { cleanup, render } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ClipVideoStatus, type PlaybackSource } from "@/api-client";
import { ClipVideoStage } from "./ClipVideoStage";

const stream = vi.hoisted(() => ({
  attached: [] as readonly PlaybackSource[][],
}));

vi.mock("@/shared/utils/videoStream", () => ({
  attachStream: (_video: HTMLVideoElement, sources: PlaybackSource[]) => {
    (stream.attached as PlaybackSource[][]).push(sources);
    return () => undefined;
  },
}));

afterEach(() => {
  cleanup();
  (stream.attached as PlaybackSource[][]).length = 0;
});

const mp4: PlaybackSource[] = [
  {
    url: "https://media.example/clips/a/v1/av1.mp4",
    type: 'video/mp4; codecs="av01.0.08M.08,opus"',
  },
];
const thumbnail = "https://media.example/clips/a/v1/thumbnail.jpg";

describe("ClipVideoStage", () => {
  it("plays a ready clip with poster and attaches its sources", () => {
    const view = render(
      <ClipVideoStage
        status={ClipVideoStatus.Ready}
        sources={mp4}
        poster={thumbnail}
        title="A"
      />,
    );
    const video = view.container.querySelector("video");
    expect(video?.getAttribute("poster")).toBe(thumbnail);
    expect(stream.attached).toEqual([mp4]);
    expect(view.queryByRole("status")).toBeNull();
  });

  it("shows processing status (never the player) across arriving states, progress, and thumbnail arrival", () => {
    const view = render(
      <ClipVideoStage
        status={ClipVideoStatus.AwaitingUpload}
        encodeProgress={0}
        sources={[]}
        poster={null}
        title="A"
      />,
    );
    expect(view.container.querySelector("video")).toBeNull();
    expect(stream.attached).toEqual([]);
    expect(view.getByRole("status").textContent).toContain("Processing");
    expect(view.container.querySelector(".rs-thumb-progress")).toBeNull();
    expect(view.container.querySelector("img")).toBeNull();

    view.rerender(
      <ClipVideoStage
        status={ClipVideoStatus.Uploaded}
        encodeProgress={0}
        sources={[]}
        poster={null}
        title="A"
      />,
    );
    expect(view.getByRole("status").textContent).toContain("Processing");

    view.rerender(
      <ClipVideoStage
        status={ClipVideoStatus.Processing}
        encodeProgress={25}
        sources={[]}
        poster={null}
        title="A"
      />,
    );
    expect(view.getByRole("status").textContent).toContain("Processing 25%");
    expect(
      (view.container.querySelector(".rs-thumb-progress span") as HTMLElement)
        .style.width,
    ).toBe("25%");

    view.rerender(
      <ClipVideoStage
        status={ClipVideoStatus.Processing}
        encodeProgress={60}
        sources={[]}
        poster={thumbnail}
        title="A"
      />,
    );
    expect(view.container.querySelector("img")?.getAttribute("src")).toBe(
      thumbnail,
    );
    expect(view.container.querySelector("video")).toBeNull();
  });

  it("shows encode and upload failures as alerts without spinner or player", () => {
    const view = render(
      <ClipVideoStage
        status={ClipVideoStatus.EncodeFailed}
        encodeProgress={80}
        sources={[]}
        poster={thumbnail}
        title="A"
      />,
    );
    expect(view.getByRole("alert").textContent).toContain(
      "This clip couldn't be processed.",
    );
    expect(view.container.querySelector("img")?.getAttribute("src")).toBe(
      thumbnail,
    );
    expect(view.container.querySelector(".rs-spinner")).toBeNull();
    expect(view.container.querySelector(".rs-thumb-progress")).toBeNull();
    expect(view.container.querySelector("video")).toBeNull();
    expect(view.queryByText("This clip can't play on this device.")).toBeNull();

    view.rerender(
      <ClipVideoStage
        status={ClipVideoStatus.UploadFailed}
        encodeProgress={0}
        sources={[]}
        poster={null}
        title="A"
      />,
    );
    expect(view.getByRole("alert").textContent).toContain(
      "This clip's upload didn't finish.",
    );
  });
});
