import { StrictMode } from "react";
import ReactDOM from "react-dom/client";
import { RouterProvider, createRouter } from "@tanstack/react-router";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { routeTree } from "./routeTree.gen";
import { reloadOnStaleChunk } from "./shared/utils/staleChunkReload";
import "@fontsource-variable/instrument-sans";
// The full build carries Fraunces' optical size, SOFT and WONK axes, which the display type uses.
import "@fontsource-variable/fraunces/full.css";
import "@fontsource-variable/fraunces/full-italic.css";
// The handwritten note on the landing page, fetched only where it is used.
import "@fontsource/caveat/latin-500.css";
// @pluscosmic/ui's tokens, base styles and controls first; reelshelf.css adds its own tokens under the same
// selectors and adjusts the controls where it places them.
import "@pluscosmic/ui/styles.css";
import "./styles/reelshelf.css";
import "./styles/wooden-shelf.css";
import "./styles/landing-page.css";

// After a deploy, a chunk this tab hasn't loaded yet is gone; reload into the new build instead of failing.
reloadOnStaleChunk();

// Inside Discord (served from its proxy origin) the app is the watch room only; the SDK, SignalR and
// Effect UI runtime stay out of the regular bundle. In dev, `?activity-demo` mounts the same Effect UI
// Activity against in-memory Layers so it (and Effect UI DevTools) can be exercised outside Discord.
const isDiscordActivity = window.location.hostname.endsWith(".discordsays.com");
const isActivityDemo =
  import.meta.env.DEV &&
  new URLSearchParams(window.location.search).has("activity-demo");

// Create a new router instance
const router = createRouter({
  routeTree,
  context: {},
  defaultPreload: "intent",
  scrollRestoration: true,
  defaultStructuralSharing: true,
  defaultPreloadStaleTime: 0,
});

// Register the router instance for type safety
declare module "@tanstack/react-router" {
  interface Register {
    router: typeof router;
  }
}

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      retry: 1,
      refetchOnWindowFocus: false,
      staleTime: 0,
    },
  },
});

// Render the app
const rootElement = document.getElementById("app");
if (rootElement && !rootElement.innerHTML) {
  if (isDiscordActivity || isActivityDemo) {
    // Discord's client is dark, and the stored site preference lives on another origin anyway.
    document.documentElement.dataset.theme = "dark";
    void (async () => {
      const { mountActivity } =
        await import("./components/Activity/mountActivity");
      if (isActivityDemo) {
        await mountActivity(rootElement, { mode: "demo" });
        return;
      }
      const { createLiveActivityBridge } =
        await import("./shared/services/activityBridge");
      await mountActivity(rootElement, {
        mode: "live",
        bridge: createLiveActivityBridge(),
      });
    })();
  } else {
    const root = ReactDOM.createRoot(rootElement);
    root.render(
      <StrictMode>
        <QueryClientProvider client={queryClient}>
          <RouterProvider router={router} />
        </QueryClientProvider>
      </StrictMode>,
    );
  }
}
