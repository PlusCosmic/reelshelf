// @vitest-environment jsdom
import { StrictMode, useState } from "react";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { AddCategoryModal } from "./AddCategoryModal";

vi.mock("@/hooks/queries", () => ({
  useGameSearch: () => ({ data: [], isLoading: false }),
  useAddGameFromIgdb: () => ({ mutate: vi.fn(), isPending: false }),
  useAddCustomCategory: () => ({ mutate: vi.fn(), isPending: false }),
}));

afterEach(() => cleanup());

function Page() {
  const [opened, setOpened] = useState(false);
  return (
    <>
      <button type="button" onClick={() => setOpened(true)}>
        New book
      </button>
      <AddCategoryModal opened={opened} onClose={() => setOpened(false)} />
    </>
  );
}

/** Opens the dialog the way a person does: with focus on the button that opens it. */
function openDialog() {
  const opener = screen.getByRole("button", { name: "New book" });
  opener.focus();
  fireEvent.click(opener);
  return opener;
}

describe("AddCategoryModal", () => {
  // StrictMode replays effects on mount, as the dev server does; the field must end up with focus either way.
  it.each([
    ["once", false],
    ["replayed, as in development", true],
  ])(
    "opens with focus in the game title field (effects %s), and Escape gives focus back to the opener",
    (_label, strict) => {
      render(
        strict ? (
          <StrictMode>
            <Page />
          </StrictMode>
        ) : (
          <Page />
        ),
      );
      const opener = openDialog();

      expect(screen.getByRole("dialog", { name: "Add a game" })).toBeTruthy();
      expect(document.activeElement).toBe(screen.getByLabelText("Game title"));

      fireEvent.keyDown(window, { key: "Escape" });
      expect(screen.queryByRole("dialog")).toBeNull();
      expect(document.activeElement).toBe(opener);
    },
  );

  it("opens on the tab it was left on with focus in that tab's first field", () => {
    render(<Page />);
    openDialog();
    fireEvent.click(screen.getByRole("tab", { name: "Something else" }));
    fireEvent.keyDown(window, { key: "Escape" });

    openDialog();
    expect(document.activeElement).toBe(screen.getByLabelText("Name"));
  });
});
