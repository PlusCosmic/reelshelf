// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { lastProviderStorageKey } from "@/shared/services/auth";
import { SignUpOptions } from "./SignUpOptions";

const mocks = vi.hoisted(() => ({ startLogin: vi.fn() }));

vi.mock("@/shared/services/auth", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/shared/services/auth")>()),
  startLogin: mocks.startLogin,
}));

const returnUrl = "https://reelshelf.example/sign-up";
const smaller = () =>
  screen
    .getAllByRole("button")
    .filter((button) => button.className.includes("rs-signup-provider-other"))
    .map((button) => button.getAttribute("aria-label"));

afterEach(() => {
  cleanup();
  mocks.startLogin.mockReset();
  window.localStorage.clear();
});

describe("SignUpOptions", () => {
  it("puts Discord and Twitch first, and the other providers in a row below", () => {
    render(
      <SignUpOptions
        returnUrl={returnUrl}
        providers={["discord", "twitch", "google", "apple"]}
      />,
    );

    expect(
      screen.getAllByRole("button").map((button) => button.textContent),
    ).toEqual([
      "Continue with Discord",
      "Continue with Twitch",
      "Continue with Google",
      "Continue with Apple",
    ]);
    expect(smaller()).toEqual(["Continue with Google", "Continue with Apple"]);

    fireEvent.click(
      screen.getByRole("button", { name: "Continue with Google" }),
    );
    expect(mocks.startLogin).toHaveBeenCalledWith("google", returnUrl);
  });

  it("leaves Apple out until it is offered", () => {
    render(<SignUpOptions returnUrl={returnUrl} />);

    expect(smaller()).toEqual(["Continue with Google"]);
  });

  it("never welcomes anyone back, even in a browser that has signed in before", () => {
    window.localStorage.setItem(lastProviderStorageKey, "google");
    render(<SignUpOptions returnUrl={returnUrl} />);

    expect(screen.getByText("Create an account")).toBeTruthy();
    expect(screen.queryByText("Welcome back")).toBeNull();
    expect(screen.queryByText("Last used")).toBeNull();
  });
});
