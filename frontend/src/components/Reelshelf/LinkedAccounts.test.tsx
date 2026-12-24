// @vitest-environment jsdom
import { cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { LinkedAccounts } from "./LinkedAccounts";

type Identity = {
  provider: string;
  providerUserId: string;
  username: string;
  displayName: string | null;
  avatarUrl: string | null;
  email: string | null;
  linkedAt: Date;
  isPrimary: boolean;
};

const mocks = vi.hoisted(() => ({
  identities: [] as Identity[],
  features: new Set<string>(),
}));

vi.mock("@/hooks/queries", () => ({
  useLinkedIdentities: () => ({
    data: mocks.identities,
    isLoading: false,
    isError: false,
  }),
  useUnlinkIdentity: () => ({ mutate: vi.fn(), isPending: false }),
}));

vi.mock("@/hooks/featureFlags.queries", () => ({
  useFeature: (key: string) => mocks.features.has(key),
}));

afterEach(() => {
  cleanup();
  mocks.identities = [];
  mocks.features.clear();
});

function identity(overrides: Partial<Identity>): Identity {
  return {
    provider: "discord",
    providerUserId: "1001",
    username: "harry",
    displayName: "Harry",
    avatarUrl: null,
    email: null,
    linkedAt: new Date("2026-12-01T00:00:00Z"),
    isPrimary: false,
    ...overrides,
  };
}

describe("LinkedAccounts", () => {
  it("shows Apple without a handle, like Google, and offers the providers not yet linked", () => {
    mocks.identities = [
      identity({ isPrimary: true }),
      identity({
        provider: "apple",
        providerUserId: "001234.abc",
        username: "abc@privaterelay.appleid.com",
        displayName: "Harry Smith",
        email: "abc@privaterelay.appleid.com",
      }),
    ];

    const { container } = render(<LinkedAccounts notice={null} />);

    expect(screen.getByText("Discord · @harry")).toBeTruthy();
    expect(screen.getByText("Apple")).toBeTruthy();
    expect(screen.queryByText(/@abc@privaterelay/)).toBeNull();
    expect(screen.getByText("abc@privaterelay.appleid.com")).toBeTruthy();
    expect(
      container.querySelector('.rs-linked-provider[data-provider="apple"]'),
    ).toBeTruthy();
    expect(
      screen
        .getAllByRole("button", { name: /^Link / })
        .map((button) => button.textContent),
    ).toEqual(["Link Twitch", "Link Google"]);
  });

  it("names each Unlink after the sign-in it unlinks, with the same word on every button", () => {
    mocks.identities = [
      identity({ isPrimary: true }),
      identity({ provider: "twitch", providerUserId: "2002" }),
      identity({ provider: "google", providerUserId: "3003" }),
    ];

    render(<LinkedAccounts notice={null} />);

    for (const provider of ["Discord", "Twitch", "Google"]) {
      expect(
        screen.getByRole("button", { name: `Unlink ${provider}` }).textContent,
      ).toBe("Unlink");
    }
    expect(screen.queryByRole("button", { name: "Unlink" })).toBeNull();
  });

  it("names an Apple identity that shared no name or email after Apple", () => {
    mocks.identities = [
      identity({ isPrimary: true }),
      identity({
        provider: "apple",
        providerUserId: "001234.abc",
        username: "001234.abc",
        displayName: null,
      }),
    ];

    render(<LinkedAccounts notice={null} />);

    expect(screen.getAllByText("Apple")).toHaveLength(2);
    expect(screen.queryByText("001234.abc")).toBeNull();
    expect(screen.queryByRole("button", { name: "Link Apple" })).toBeNull();
  });

  it("hides Link Apple until apple-sign-in is enabled, while still showing linked Apple accounts", () => {
    mocks.identities = [identity({ isPrimary: true })];

    const { rerender } = render(<LinkedAccounts notice={null} />);
    expect(
      screen
        .getAllByRole("button", { name: /^Link / })
        .map((button) => button.textContent),
    ).toEqual(["Link Twitch", "Link Google"]);

    mocks.features.add("apple-sign-in");
    rerender(<LinkedAccounts notice={null} />);
    expect(
      screen
        .getAllByRole("button", { name: /^Link / })
        .map((button) => button.textContent),
    ).toEqual(["Link Twitch", "Link Google", "Link Apple"]);
  });
});
