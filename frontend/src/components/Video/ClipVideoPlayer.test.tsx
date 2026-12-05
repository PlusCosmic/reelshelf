// @vitest-environment jsdom
import { act, cleanup, render } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { PlaybackSource } from "@/api-client";
import type { StreamCallbacks } from "@/shared/utils/videoStream";
import { ClipVideoPlayer } from "./ClipVideoPlayer";

const stream = vi.hoisted(() => ({
  attached: [] as {
    sources: readonly PlaybackSource[];
    detached: boolean;
    callbacks: StreamCallbacks;
  }[],
}));

const fallback = vi.hoisted(() => ({
  reported: [] as { url: string; type: string }[],
}));

vi.mock("@/shared/services/playbackFallback", () => ({
  reportPlaybackFallback: (skipped: { url: string; type: string }) => {
    fallback.reported.push(skipped);
  },
}));

vi.mock("@/shared/utils/videoStream", () => ({
  attachStream: (
    _video: HTMLVideoElement,
    sources: readonly PlaybackSource[],
    callbacks: StreamCallbacks,
  ) => {
    const entry = { sources, detached: false, callbacks };
    stream.attached.push(entry);
    return () => {
      entry.detached = true;
    };
  },
}));

afterEach(() => {
  cleanup();
  stream.attached.length = 0;
  fallback.reported.length = 0;
  window.localStorage.clear();
});

const mp4 = (url: string): PlaybackSource[] => [{ url, type: "video/mp4" }];
const first = "https://media.example/clips/a/v1/av1.mp4";
const second = "https://media.example/clips/b/v1/av1.mp4";

describe("ClipVideoPlayer", () => {
  it("keeps the stream for equivalent source arrays and detaches on source change or unmount", () => {
    const view = render(<ClipVideoPlayer sources={mp4(first)} title="A" />);
    view.rerender(<ClipVideoPlayer sources={mp4(first)} title="A" />);
    expect(stream.attached).toHaveLength(1);
    expect(stream.attached[0].detached).toBe(false);

    view.rerender(<ClipVideoPlayer sources={mp4(second)} title="B" />);
    expect(
      stream.attached.map((entry) => [entry.sources[0].url, entry.detached]),
    ).toEqual([
      [first, true],
      [second, false],
    ]);

    view.unmount();
    expect(stream.attached[1].detached).toBe(true);
  });

  it("sets data-loaded only once the current clip has a frame and resets on source change", () => {
    const view = render(<ClipVideoPlayer sources={mp4(first)} title="A" />);
    const video = view.container.querySelector("video")!;
    expect(video.hasAttribute("data-loaded")).toBe(false);

    act(() => void video.dispatchEvent(new Event("loadeddata")));
    expect(video.hasAttribute("data-loaded")).toBe(true);

    view.rerender(<ClipVideoPlayer sources={mp4(second)} title="B" />);
    expect(video.hasAttribute("data-loaded")).toBe(false);
  });

  it("shows a fatal error alert until the next clip and retries afresh when returning to it", () => {
    const view = render(<ClipVideoPlayer sources={mp4(first)} title="A" />);
    act(() => stream.attached[0].callbacks.onFatal());
    expect(view.getByRole("alert").textContent).toContain("didn't play");

    view.rerender(<ClipVideoPlayer sources={mp4(second)} title="B" />);
    expect(view.queryByRole("alert")).toBeNull();

    view.rerender(<ClipVideoPlayer sources={mp4(first)} title="A" />);
    expect(stream.attached).toHaveLength(3);
    expect(view.queryByRole("alert")).toBeNull();
    act(() => stream.attached[2].callbacks.onFatal());
    expect(view.getByRole("alert").textContent).toContain("didn't play");
  });

  it("says the clip can't play on this device when no source can, until the next clip", () => {
    const view = render(<ClipVideoPlayer sources={mp4(first)} title="A" />);
    act(() => stream.attached[0].callbacks.onUnsupported());
    expect(view.getByRole("alert").textContent).toBe(
      "This clip can't play on this device.",
    );

    view.rerender(<ClipVideoPlayer sources={mp4(second)} title="B" />);
    expect(view.queryByRole("alert")).toBeNull();
  });

  it("remembers the volume and mute state for the next player", () => {
    const view = render(<ClipVideoPlayer sources={mp4(first)} title="A" />);
    const video = view.container.querySelector("video")!;
    expect(video.volume).toBe(1);
    expect(video.muted).toBe(false);

    video.volume = 0.3;
    video.muted = true;
    act(() => void video.dispatchEvent(new Event("volumechange")));
    view.unmount();

    const next = render(<ClipVideoPlayer sources={mp4(second)} title="B" />);
    const nextVideo = next.container.querySelector("video")!;
    expect(nextVideo.volume).toBe(0.3);
    expect(nextVideo.muted).toBe(true);
  });

  it("reports a fallback to the stream service, and keeps playing when only the stream's signature changes", () => {
    const withStream = (signature: string): PlaybackSource[] => [
      { url: first, type: 'video/mp4; codecs="av01.0.08M.08"', fps: 60 },
      {
        url: `https://stream.example/clips/a/v1/index.m3u8?exp=1&sig=${signature}`,
        type: "application/vnd.apple.mpegurl",
      },
    ];
    const view = render(
      <ClipVideoPlayer sources={withStream("one")} title="A" />,
    );

    act(() =>
      stream.attached[0].callbacks.onFallback?.(
        stream.attached[0].sources[0],
        stream.attached[0].sources[1],
      ),
    );
    expect(fallback.reported).toEqual([withStream("one")[0]]);

    // A re-fetched clip has a fresh signature on the same playlist; the stream stays attached.
    view.rerender(<ClipVideoPlayer sources={withStream("two")} title="A" />);
    expect(stream.attached).toHaveLength(1);
    expect(stream.attached[0].detached).toBe(false);
  });
});
