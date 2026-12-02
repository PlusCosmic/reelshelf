import { QueryClient } from "@tanstack/react-query";
import { describe, expect, it } from "vitest";
import {
  ClipVideoStatus,
  type Clip,
  type PagedClipsResponse,
} from "@/api-client";
import {
  arrivingClipRefetchInterval,
  CLIP_ARRIVING_POLL_MS,
  markClipViewedInCachedPages,
} from "./clips.queries";

function clip(clipId: string, isViewed: boolean): Clip {
  return { clipId, isViewed } as Clip;
}

function page(...clips: Clip[]): PagedClipsResponse {
  return { clips, totalClips: clips.length, totalPages: 1 };
}

describe("markClipViewedInCachedPages", () => {
  it("marks the clip viewed across all cached pages and list filter queries", () => {
    const queryClient = new QueryClient();
    const unfiltered = ["clips", "list", { categoryId: "game-1" }];
    const tagged = ["clips", "list", { categoryId: "game-1", tag: "ace" }];
    queryClient.setQueryData(unfiltered, {
      pageParams: [1, 2],
      pages: [
        page(clip("a", false), clip("b", false)),
        page(clip("c", false), clip("a", false)),
      ],
    });
    queryClient.setQueryData(tagged, {
      pageParams: [1],
      pages: [page(clip("a", false))],
    });

    markClipViewedInCachedPages(queryClient, "a");

    const unfilteredPages = queryClient.getQueryData<{
      pages: PagedClipsResponse[];
    }>(unfiltered)!.pages;
    expect(unfilteredPages[0].clips.map((item) => item.isViewed)).toEqual([
      true,
      false,
    ]);
    expect(unfilteredPages[1].clips.map((item) => item.isViewed)).toEqual([
      false,
      true,
    ]);
    const taggedPages = queryClient.getQueryData<{
      pages: PagedClipsResponse[];
    }>(tagged)!.pages;
    expect(taggedPages[0].clips[0].isViewed).toBe(true);
  });

  it("leaves an empty cache alone", () => {
    const queryClient = new QueryClient();
    expect(() => markClipViewedInCachedPages(queryClient, "a")).not.toThrow();
  });
});

describe("arrivingClipRefetchInterval", () => {
  const withStatus = (status: ClipVideoStatus) =>
    ({ video: { status, encodeProgress: 0 } }) as Clip;

  it("polls only while a clip is arriving and stops once ready, failed, or absent", () => {
    const cases: [Clip | null | undefined, number | false][] = [
      [withStatus(ClipVideoStatus.AwaitingUpload), CLIP_ARRIVING_POLL_MS],
      [withStatus(ClipVideoStatus.Uploaded), CLIP_ARRIVING_POLL_MS],
      [withStatus(ClipVideoStatus.Processing), CLIP_ARRIVING_POLL_MS],
      [withStatus(ClipVideoStatus.Ready), false],
      [withStatus(ClipVideoStatus.EncodeFailed), false],
      [withStatus(ClipVideoStatus.UploadFailed), false],
      [undefined, false],
      [null, false],
    ];

    for (const [input, expected] of cases) {
      expect(arrivingClipRefetchInterval(input)).toBe(expected);
    }
  });
});
