import type { FlagPreviewResponse } from "@/api-client";
import { createFlagPreviewApi } from "./apiClients";
import type { FeatureFlagKey } from "./featureFlags";

/** Kept here rather than with its hook, so signing out can keep the query without importing the hook's module. */
export const flagPreviewQueryKey = ["flag-preview"] as const;

/** The longest device name the API takes. */
export const maxPreviewDeviceLength = 40;

export type FlagPreview = FlagPreviewResponse;
export type FlagOverrides = Partial<Record<FeatureFlagKey, boolean>>;

/** What an admin set this browser to preview; inactive for everyone else. The cookie itself can't be read here. */
export async function fetchFlagPreview(): Promise<FlagPreview> {
  return createFlagPreviewApi().getFlagPreview();
}

/** Replaces this browser's preview; with nothing fixed and no device name, the API ends it. Admins only. */
export async function setFlagPreview({
  overrides,
  device,
}: {
  overrides: FlagOverrides;
  device: string;
}): Promise<FlagPreview> {
  return createFlagPreviewApi().setFlagPreview({
    setFlagPreviewRequest: { overrides, device: device.trim() || null },
  });
}

export async function clearFlagPreview(): Promise<void> {
  await createFlagPreviewApi().clearFlagPreview();
}
