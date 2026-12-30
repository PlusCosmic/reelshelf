import {
  AdminAccountEndpointsApi,
  AuthEndpointsApi,
  BillingEndpointsApi,
  ClipBinEndpointsApi,
  ClipSearchEndpointsApi,
  ClipsEndpointsApi,
  ClipSummaryEndpointsApi,
  ClipTranscriptionEndpointsApi,
  ContentReportEndpointsApi,
  DeviceEndpointsApi,
  Configuration as ClipsConfiguration,
  DiscordActivityEndpointsApi,
  FeatureFlagPreviewEndpointsApi,
  UserEndpointsApi,
  GameCategoryEndpointsApi,
  LandingShelfEndpointsApi,
  LegendDetectionEndpointsApi,
  MultipartUploadEndpointsApi,
  OverLimitEndpointsApi,
  PlanEndpointsApi,
  PlaybackEndpointsApi,
  SharedClipsEndpointsApi,
  TwitchClipsEndpointsApi,
} from "@/api-client";
import { apiConfig } from "../config/apiConfig";
import { createApiErrorMiddleware } from "./apiError";

const clientOptions = {
  basePath: apiConfig.baseUrl,
  credentials: "include" as const,
  middleware: [createApiErrorMiddleware()],
};

export function createClipsApi() {
  return new ClipsEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createClipBinApi() {
  return new ClipBinEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createClipSearchApi() {
  return new ClipSearchEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createSharedClipsApi() {
  return new SharedClipsEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createGameCategoryApi() {
  return new GameCategoryEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createLandingShelfApi() {
  return new LandingShelfEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createUserApi() {
  return new UserEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createFlagPreviewApi() {
  return new FeatureFlagPreviewEndpointsApi(
    new ClipsConfiguration(clientOptions),
  );
}

export function createAuthApi() {
  return new AuthEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createContentReportApi() {
  return new ContentReportEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createAdminAccountApi() {
  return new AdminAccountEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createPlanApi() {
  return new PlanEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createOverLimitApi() {
  return new OverLimitEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createBillingApi() {
  return new BillingEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createLegendDetectionApi() {
  return new LegendDetectionEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createClipTranscriptionApi() {
  return new ClipTranscriptionEndpointsApi(
    new ClipsConfiguration(clientOptions),
  );
}

export function createClipSummaryApi() {
  return new ClipSummaryEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createMultipartUploadApi() {
  return new MultipartUploadEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createTwitchClipsApi() {
  return new TwitchClipsEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createDiscordActivityApi(roomToken?: string) {
  return new DiscordActivityEndpointsApi(
    new ClipsConfiguration({
      ...clientOptions,
      // Room endpoints take the Activity's room token, never the site cookie.
      headers: roomToken ? { Authorization: `Bearer ${roomToken}` } : undefined,
    }),
  );
}

export function createDeviceApi() {
  return new DeviceEndpointsApi(new ClipsConfiguration(clientOptions));
}

export function createPlaybackApi() {
  return new PlaybackEndpointsApi(new ClipsConfiguration(clientOptions));
}
