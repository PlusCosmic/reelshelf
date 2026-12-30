import type { LandingShelfResponse } from "@/api-client";
import { createLandingShelfApi } from "./apiClients";

/**
 * Today's popular games for the landing page's example shelf, empty until the API has fetched them, and whether
 * visitors get the refreshed page. Never from the browser's own cache: browsers don't reliably tell apart answers that
 * vary by cookie, so an admin's flag preview could be shown the answer from before it.
 */
export async function fetchLandingShelf(): Promise<LandingShelfResponse> {
  return createLandingShelfApi().getLandingShelf({ cache: "no-store" });
}
