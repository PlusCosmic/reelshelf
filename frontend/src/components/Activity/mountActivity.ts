import { Query } from "@effect/ui";
import { BrowserHost } from "@effect/ui/html";
import { Effect, Fiber, Layer } from "effect";
import { ActivityApp } from "./ActivityApp";
import { ActivityBackend, type ActivityBridge } from "./services";

export type MountActivityOptions =
  | { readonly mode: "live"; readonly bridge: ActivityBridge }
  | { readonly mode: "demo" };

/**
 * Mounts the Effect UI Discord Activity into `container` and returns a teardown handle.
 * In Vite dev builds, `@effect/ui-devtools` and demo fixtures are loaded lazily so they stay out
 * of the production Activity chunk.
 */
export async function mountActivity(
  container: HTMLElement,
  options: MountActivityOptions,
): Promise<() => void> {
  const backendLayer =
    options.mode === "demo"
      ? (await import("./demoLayer")).ActivityDemoBackendLayer
      : ActivityBackend.layerFromBridge(options.bridge);

  const devToolsLayer = import.meta.env.DEV
    ? (await import("@effect/ui-devtools")).DevTools.layer({
        position: "BottomRight",
      })
    : Layer.empty;

  const Main = BrowserHost.mount(ActivityApp, {}, container).pipe(
    Layer.provide(Query.layer()),
    Layer.provide(backendLayer),
    Layer.provide(devToolsLayer),
  );

  const fiber = Effect.runFork(Layer.launch(Main));
  return () => {
    void Effect.runFork(Fiber.interrupt(fiber));
  };
}
