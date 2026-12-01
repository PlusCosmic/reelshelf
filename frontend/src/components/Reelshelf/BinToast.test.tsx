// @vitest-environment jsdom
import type { ReactNode } from "react";
import { act, cleanup, fireEvent, render } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { binCopy } from "@/copy/bin";
import { BinProvider, useBin } from "./BinToast";

const mocks = vi.hoisted(() => ({
  binClips: vi.fn(async (target: { clipIds: string[] }) => ({
    clipIds: target.clipIds,
  })),
  restore: vi.fn(async (clipIds: string[]) => ({ clipIds })),
  move: vi.fn(
    async (request: {
      target: { clipIds: string[] };
      categoryId: string;
    }): Promise<{
      moved: { clipId: string; fromCategoryId: string }[];
      skippedIds: string[];
    }> => ({
      moved: request.target.clipIds.map((clipId) => ({
        clipId,
        fromCategoryId: "elsewhere",
      })),
      skippedIds: [],
    }),
  ),
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children }: { children: ReactNode }) => <a>{children}</a>,
}));

vi.mock("@/hooks/bin.queries", () => ({
  useBinClips: () => ({ mutateAsync: mocks.binClips, isPending: false }),
  useRestoreClips: () => ({ mutateAsync: mocks.restore, isPending: false }),
}));

vi.mock("@/hooks/clipMove.queries", () => ({
  useMoveClips: () => ({ mutateAsync: mocks.move, isPending: false }),
}));

let actions: ReturnType<typeof useBin> | null = null;
function Capture() {
  actions = useBin();
  return null;
}

function renderProvider() {
  return render(
    <BinProvider>
      <Capture />
    </BinProvider>,
  );
}

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
  vi.useRealTimers();
  actions = null;
});

describe("BinProvider", () => {
  it("undoes a move by sending each clip back to the book it came from", async () => {
    mocks.move.mockResolvedValueOnce({
      moved: [
        { clipId: "a", fromCategoryId: "apex" },
        { clipId: "b", fromCategoryId: "doom" },
        { clipId: "c", fromCategoryId: "apex" },
      ],
      skippedIds: ["d"],
    });
    const view = renderProvider();

    await act(() =>
      actions!.move(
        { clipIds: ["a", "b", "c", "d"] },
        { id: "valorant", name: "Valorant" },
      ),
    );
    expect(
      view.getByText(
        "3 clips moved to Valorant. 1 stayed put: that book already has the same video.",
      ),
    ).toBeTruthy();
    mocks.move.mockClear();
    await act(async () => fireEvent.click(view.getByText("Undo")));

    expect(mocks.move.mock.calls.map(([request]) => request)).toEqual([
      { target: { clipIds: ["a", "c"] }, categoryId: "apex" },
      { target: { clipIds: ["b"] }, categoryId: "doom" },
    ]);
    expect(view.getByText("3 clips moved back.")).toBeTruthy();
  });

  it("keeps a newer note when a stale move or bin undo finishes late", async () => {
    const view = renderProvider();

    // Stale move undo
    await act(() =>
      actions!.move({ clipIds: ["a"] }, { id: "valorant", name: "Valorant" }),
    );
    let finishMoveUndo!: (value: {
      moved: { clipId: string; fromCategoryId: string }[];
      skippedIds: string[];
    }) => void;
    mocks.move.mockImplementationOnce(
      () => new Promise((resolve) => (finishMoveUndo = resolve)),
    );
    fireEvent.click(view.getByText("Undo"));
    await act(() => actions!.bin({ clipIds: ["b", "c"] }));
    await act(async () =>
      finishMoveUndo({
        moved: [{ clipId: "a", fromCategoryId: "valorant" }],
        skippedIds: [],
      }),
    );
    expect(view.getByText("2 clips moved to the bin.")).toBeTruthy();
    expect(view.queryByText("Clip moved back.")).toBeNull();

    // Stale bin undo
    let finishRestore!: (value: { clipIds: string[] }) => void;
    mocks.restore.mockImplementationOnce(
      () => new Promise((resolve) => (finishRestore = resolve)),
    );
    fireEvent.click(view.getByText("Undo"));
    await act(() => actions!.bin({ clipIds: ["d", "e", "f"] }));
    await act(async () => finishRestore({ clipIds: ["b", "c"] }));
    expect(view.getByText("3 clips moved to the bin.")).toBeTruthy();
    expect(view.queryByText(/put back/i)).toBeNull();
  });

  it("undoes via Ctrl+Z / Cmd+Z shortcut and ignores shortcuts while typing in an input", async () => {
    const view = renderProvider();
    const input = document.createElement("input");
    view.container.appendChild(input);

    await act(() => actions!.bin({ clipIds: ["a"] }));

    // Typing inside an input ignores Ctrl+Z / Cmd+Z.
    await act(async () => {
      input.dispatchEvent(
        new KeyboardEvent("keydown", {
          key: "z",
          ctrlKey: true,
          bubbles: true,
        }),
      );
      input.dispatchEvent(
        new KeyboardEvent("keydown", {
          key: "z",
          metaKey: true,
          bubbles: true,
        }),
      );
    });
    expect(mocks.restore).not.toHaveBeenCalled();

    // Ctrl+Z on window undoes the bin.
    await act(async () => {
      window.dispatchEvent(
        new KeyboardEvent("keydown", { key: "z", ctrlKey: true }),
      );
    });
    expect(mocks.restore).toHaveBeenCalledWith(["a"]);
    expect(await view.findByText("Clip put back.")).toBeTruthy();

    // Cmd+Z undoes a move too.
    await act(() =>
      actions!.move({ clipIds: ["b"] }, { id: "valorant", name: "Valorant" }),
    );
    mocks.move.mockClear();
    await act(async () => {
      window.dispatchEvent(
        new KeyboardEvent("keydown", { key: "z", metaKey: true }),
      );
    });
    expect(mocks.move).toHaveBeenCalledTimes(1);
    expect(await view.findByText("Clip moved back.")).toBeTruthy();
  });

  it("lets go of a note closed while it had focus, so the next one still auto-dismisses", async () => {
    vi.useFakeTimers();
    const view = renderProvider();

    await act(() => actions!.bin({ clipIds: ["a"] }));
    const dismiss = view.getByLabelText("Dismiss");
    fireEvent.focus(dismiss);
    fireEvent.click(dismiss);
    expect(view.queryByText("Clip moved to the bin.")).toBeNull();

    await act(() => actions!.bin({ clipIds: ["b"] }));
    expect(view.getByText("Clip moved to the bin.")).toBeTruthy();
    act(() => vi.advanceTimersByTime(10_000));
    expect(view.queryByText("Clip moved to the bin.")).toBeNull();
  });

  it("shows error toasts when bin, move, or undo mutations reject", async () => {
    const view = renderProvider();

    mocks.binClips.mockRejectedValueOnce(new Error("boom"));
    await act(async () => {
      await expect(actions!.bin({ clipIds: ["a"] })).rejects.toThrow("boom");
    });
    expect(view.getByText(binCopy.toast.binFailed)).toBeTruthy();

    mocks.move.mockRejectedValueOnce(new Error("boom"));
    await act(async () => {
      await expect(
        actions!.move({ clipIds: ["a"] }, { id: "val", name: "Valorant" }),
      ).rejects.toThrow("boom");
    });
    expect(view.getByText(binCopy.move.failed)).toBeTruthy();

    // Bin succeeds, then undo restore rejects.
    await act(() => actions!.bin({ clipIds: ["a"] }));
    mocks.restore.mockRejectedValueOnce(new Error("restore failed"));
    await act(async () => fireEvent.click(view.getByText("Undo")));
    expect(view.getByText(binCopy.toast.undoFailed)).toBeTruthy();

    // Move succeeds, then undo move rejects.
    await act(() =>
      actions!.move({ clipIds: ["b"] }, { id: "val", name: "Valorant" }),
    );
    mocks.move.mockRejectedValueOnce(new Error("undo move failed"));
    await act(async () => fireEvent.click(view.getByText("Undo")));
    expect(view.getByText(binCopy.move.undoFailed)).toBeTruthy();
  });
});
