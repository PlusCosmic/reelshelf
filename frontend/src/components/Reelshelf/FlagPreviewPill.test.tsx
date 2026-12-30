// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { shellCopy } from "@/copy/shell";
import { FlagPreviewPill } from "./FlagPreviewPill";

const copy = shellCopy.flagPreview;

const mocks = vi.hoisted(() => ({
  preview: { data: undefined as unknown },
  useCurrentUser: vi.fn(),
  clear: { isPending: false, isError: false, mutate: vi.fn() },
}));

vi.mock("@/hooks/flagPreview.queries", () => ({
  useFlagPreview: () => mocks.preview,
  useClearFlagPreview: () => mocks.clear,
}));
vi.mock("@/hooks/auth.queries", () => ({
  useCurrentUser: mocks.useCurrentUser,
}));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => (
    <a href={to}>{children}</a>
  ),
}));

const active = {
  active: true,
  device: "laptop",
  overrides: { "landing-refresh": true, "apple-sign-in": false },
  expiresAt: new Date(),
};

beforeEach(() => {
  mocks.preview = { data: active };
  mocks.clear = { isPending: false, isError: false, mutate: vi.fn() };
  mocks.useCurrentUser.mockReset().mockReturnValue({ data: null });
});
afterEach(cleanup);

describe("FlagPreviewPill", () => {
  it.each([
    ["while asking, or if the question fails", undefined],
    [
      "without a preview",
      { active: false, device: null, overrides: {}, expiresAt: null },
    ],
  ])(
    "shows nothing and looks up no session %s",
    (_when: string, data: unknown) => {
      mocks.preview = { data };
      const { container } = render(<FlagPreviewPill />);
      expect(container.innerHTML).toBe("");
      expect(mocks.useCurrentUser).not.toHaveBeenCalled();
    },
  );

  it("says what is previewed to someone signed out, who can clear it but not change it", () => {
    render(<FlagPreviewPill />);
    expect(screen.getByText(copy.title)).toBeTruthy();
    expect(screen.getByText("2 overrides · laptop")).toBeTruthy();
    expect(screen.queryByRole("link")).toBeNull();

    fireEvent.click(screen.getByRole("button", { name: copy.clear }));
    expect(mocks.clear.mutate).toHaveBeenCalledOnce();
  });

  it("links an admin, and nobody else, to the flags page", () => {
    mocks.useCurrentUser.mockReturnValue({ data: { isAdmin: false } });
    const view = render(<FlagPreviewPill />);
    expect(screen.queryByRole("link")).toBeNull();

    mocks.useCurrentUser.mockReturnValue({ data: { isAdmin: true } });
    view.rerender(<FlagPreviewPill />);
    expect(
      screen.getByRole("link", { name: copy.change }).getAttribute("href"),
    ).toBe("/admin/flags");
  });

  it("says so when the preview couldn't be cleared", () => {
    mocks.clear = { ...mocks.clear, isError: true };
    render(<FlagPreviewPill />);
    expect(screen.getByText(copy.clearFailed)).toBeTruthy();
  });
});
