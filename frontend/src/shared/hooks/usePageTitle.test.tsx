// @vitest-environment jsdom
import { cleanup, render } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { usePageTitle, useRoutePageTitle } from "./usePageTitle";

function Route({ title }: { title: string | null }) {
  useRoutePageTitle(title);
  return null;
}

function Page({ title }: { title?: string | null }) {
  usePageTitle(title);
  return null;
}

describe("the tab's title", () => {
  afterEach(cleanup);

  it("is the page's name, then the site's", () => {
    render(<Route title="Settings" />);
    expect(document.title).toBe("Settings · Reelshelf");
  });

  it("is the site's name alone for a page with no name of its own", () => {
    render(<Route title={null} />);
    expect(document.title).toBe("Reelshelf");
  });

  it("is what the page shows once that is known, whichever reports first", () => {
    // A child's effects run before its parent's, so the page reports before the route does.
    const view = render(
      <>
        <Page title="Apex Legends" />
        <Route title={null} />
      </>,
    );
    expect(document.title).toBe("Apex Legends · Reelshelf");

    view.rerender(
      <>
        <Page title="Minecraft" />
        <Route title={null} />
      </>,
    );
    expect(document.title).toBe("Minecraft · Reelshelf");
  });

  it("goes back to the route's name when the page leaves or stops knowing", () => {
    const view = render(
      <>
        <Page title="A clip" />
        <Route title="Bin" />
      </>,
    );
    expect(document.title).toBe("A clip · Reelshelf");

    view.rerender(
      <>
        <Page title={undefined} />
        <Route title="Bin" />
      </>,
    );
    expect(document.title).toBe("Bin · Reelshelf");

    view.rerender(<Route title="Bin" />);
    expect(document.title).toBe("Bin · Reelshelf");
  });
});
