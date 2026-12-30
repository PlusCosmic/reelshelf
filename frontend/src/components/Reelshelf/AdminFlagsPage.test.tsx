// @vitest-environment jsdom
import {
  cleanup,
  fireEvent,
  render,
  screen,
  within,
} from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { adminCopy } from "@/copy/admin";
import { featureFlagKeys } from "@/shared/services/featureFlags";
import { AdminFlagsPage } from "./AdminFlagsPage";

const copy = adminCopy.flags;

const mocks = vi.hoisted(() => {
  const mutation = () => ({
    isPending: false,
    error: null as Error | null,
    mutate: vi.fn(),
    reset: vi.fn(),
  });
  return {
    mutation,
    user: { data: undefined as unknown, isLoading: false },
    preview: { data: undefined as unknown, isError: false },
    save: mutation(),
    clear: mutation(),
  };
});

vi.mock("@/hooks/auth.queries", () => ({ useCurrentUser: () => mocks.user }));
vi.mock("@/hooks/featureFlags.queries", () => ({
  useFeatures: () => ({ data: ["clip-search"] }),
}));
vi.mock("@/hooks/flagPreview.queries", () => ({
  useFlagPreview: () => mocks.preview,
  useSetFlagPreview: () => mocks.save,
  useClearFlagPreview: () => mocks.clear,
}));

const inactive = {
  active: false,
  device: null,
  overrides: {},
  expiresAt: null,
};
const active = {
  active: true,
  device: "laptop",
  overrides: { "landing-refresh": true, "clip-search": false },
  expiresAt: new Date("2026-06-01T12:00:00Z"),
};

const choice = (flag: string, name: string) =>
  within(screen.getByRole("group", { name: copy.choose(flag) })).getByRole(
    "button",
    { name },
  );
const pressed = (flag: string, name: string) =>
  choice(flag, name).getAttribute("aria-pressed") === "true";
const button = (name: string) =>
  screen.getByRole<HTMLButtonElement>("button", { name });

beforeEach(() => {
  mocks.user = { data: { isAdmin: true }, isLoading: false };
  mocks.preview = { data: inactive, isError: false };
  mocks.save = mocks.mutation();
  mocks.clear = mocks.mutation();
});
afterEach(cleanup);

describe("AdminFlagsPage", () => {
  it("is only for admins", () => {
    mocks.user = { data: { isAdmin: false }, isLoading: false };
    render(<AdminFlagsPage />);
    expect(screen.getByText(copy.adminsOnly)).toBeTruthy();
    expect(screen.queryByRole("table")).toBeNull();
  });

  it("lists every flag with its state now, following its rollout until one is chosen", () => {
    render(<AdminFlagsPage />);
    for (const key of featureFlagKeys) {
      const row = screen.getByRole("row", { name: new RegExp(`^${key} `) });
      const state = key === "clip-search" ? copy.choices.on : copy.choices.off;
      expect(within(row).getAllByRole("cell")[0].textContent).toBe(state);
      expect(pressed(key, copy.choices.default)).toBe(true);
    }
    expect(button(copy.apply).disabled).toBe(true);
    expect(button(copy.clear).disabled).toBe(true);
  });

  it("applies the chosen flags and device name, leaving out the ones on default", () => {
    mocks.preview = { data: active, isError: false };
    render(<AdminFlagsPage />);
    expect(pressed("landing-refresh", copy.choices.on)).toBe(true);
    expect(pressed("clip-search", copy.choices.off)).toBe(true);

    fireEvent.click(choice("clip-search", copy.choices.default));
    fireEvent.click(choice("apple-sign-in", copy.choices.on));
    fireEvent.change(screen.getByLabelText(new RegExp("^Device name")), {
      target: { value: "desk" },
    });
    fireEvent.click(button(copy.apply));

    expect(mocks.save.mutate).toHaveBeenCalledWith({
      overrides: { "landing-refresh": true, "apple-sign-in": true },
      device: "desk",
    });
  });

  it("clears the preview, and starts again from what the API then says", () => {
    mocks.preview = { data: active, isError: false };
    const view = render(<AdminFlagsPage />);
    fireEvent.click(button(copy.clear));
    expect(mocks.clear.mutate).toHaveBeenCalledOnce();

    mocks.preview = { data: inactive, isError: false };
    view.rerender(<AdminFlagsPage />);
    expect(pressed("landing-refresh", copy.choices.default)).toBe(true);
  });

  it("shows why a preview was refused", () => {
    mocks.save.error = new Error("There is no flag called 'x'.");
    render(<AdminFlagsPage />);
    expect(screen.getByText("There is no flag called 'x'.")).toBeTruthy();
  });
});
