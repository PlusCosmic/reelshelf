import { useEffect } from "react";
import { pageTitlesCopy } from "@/copy/pageTitles";

// The tab's title has two sources: the route, which gives every page a name, and the page itself, which can
// name what it is showing (a game, a clip). The page's wins. Both are kept here so it doesn't matter which
// of them reports first.
let routeTitle: string | null = null;
let shownTitle: string | null = null;

function write() {
  document.title = pageTitlesCopy.format(shownTitle ?? routeTitle);
}

/** For the root route: the name of the page the router is showing, or null for the site's name alone. */
export function useRoutePageTitle(title: string | null) {
  useEffect(() => {
    routeTitle = title;
    write();
  }, [title]);
}

/** Names the tab after what the page shows. Pass null while that isn't known yet. */
export function usePageTitle(title: string | null | undefined) {
  useEffect(() => {
    if (!title) return;
    shownTitle = title;
    write();
    return () => {
      shownTitle = null;
      write();
    };
  }, [title]);
}
