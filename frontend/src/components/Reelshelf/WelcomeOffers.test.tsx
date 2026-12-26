// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { WelcomeOffers } from "./WelcomeOffers";

const mocks = vi.hoisted(() => ({
  startLink: vi.fn(),
  identities: {
    data: undefined as Array<{ provider: string }> | undefined,
    isError: false,
  },
}));

vi.mock("@/hooks/queries", () => ({
  useLinkedIdentities: () => mocks.identities,
}));

vi.mock("@/shared/services/auth", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/shared/services/auth")>()),
  startLink: mocks.startLink,
}));

function show(linked: string[] | undefined, next?: string) {
  mocks.identities = {
    data: linked?.map((provider) => ({ provider })),
    isError: false,
  };
  const onDone = vi.fn();
  render(<WelcomeOffers notice={null} next={next} onDone={onDone} />);
  return onDone;
}

const buttons = () =>
  screen.getAllByRole("button").map((button) => button.textContent);

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

describe("WelcomeOffers", () => {
  it("offers to link both to an account with neither, and can be left for later", () => {
    const onDone = show(["google"]);

    expect(buttons()).toEqual(["Link Discord", "Link Twitch", "Not now"]);
    fireEvent.click(screen.getByRole("button", { name: "Not now" }));
    expect(onDone).toHaveBeenCalledOnce();
  });

  it("shows the one they signed up with as linked and offers the other", () => {
    show(["discord"]);

    expect(screen.getByText("Discord linked")).toBeTruthy();
    expect(buttons()).toEqual(["Link Twitch", "Not now"]);
  });

  it("comes back here after linking, keeping the page they were headed for", () => {
    show(["discord"], "/device?code=KDRW-TPLM");

    fireEvent.click(screen.getByRole("button", { name: "Link Twitch" }));
    expect(mocks.startLink).toHaveBeenCalledWith(
      "twitch",
      `${window.location.origin}/welcome?next=%2Fdevice%3Fcode%3DKDRW-TPLM`,
    );
  });

  it("opens the shelf once both are linked", () => {
    const onDone = show(["google", "discord", "twitch"]);

    expect(buttons()).toEqual(["Open your shelf"]);
    fireEvent.click(screen.getByRole("button", { name: "Open your shelf" }));
    expect(onDone).toHaveBeenCalledOnce();
  });

  it("offers no link until it knows what is linked, but never holds anyone up", () => {
    show(undefined);

    expect(buttons()).toEqual(["Not now"]);
  });
});
