import type { LandingShelfResponse } from "@/api-client";
import { createLandingShelfApi } from "./apiClients";

/**
 * Today's popular games for the landing page's example shelf, empty until the API has fetched them, and whether
 * visitors get the refreshed page.
 */
export async function fetchLandingShelf(): Promise<LandingShelfResponse> {
  return createLandingShelfApi().getLandingShelf();
}
