import { createAuthApi } from "./apiClients";
import { HttpError } from "./http";

export type AuthProvider = "discord" | "twitch" | "google" | "apple";

export const authProviders: ReadonlyArray<{
  id: AuthProvider;
  label: string;
}> = [
  { id: "discord", label: "Discord" },
  { id: "twitch", label: "Twitch" },
  { id: "google", label: "Google" },
  { id: "apple", label: "Apple" },
];

/** Always-on providers shown while the API's provider list loads or if it fails, so flagged providers never flash. */
export const defaultAuthProviders: readonly AuthProvider[] = [
  "discord",
  "twitch",
  "google",
];

/** Sign-in providers offered on the anonymous sign-in page (Apple appears only when configured and flagged on). */
export async function fetchAuthProviders(): Promise<AuthProvider[]> {
  const response = await createAuthApi().getAuthProviders();
  return response.providers.filter(isAuthProvider);
}

/** Remembers which provider this browser last signed in with, so the sign-in page can offer it first. */
export const lastProviderStorageKey = "reelshelf-last-provider";

/** The provider a sign-in under way in this tab went to; it becomes the last provider only if it succeeds. */
const pendingProviderStorageKey = "reelshelf-pending-provider";

function isAuthProvider(value: unknown): value is AuthProvider {
  return authProviders.some((provider) => provider.id === value);
}

/** The provider this browser last signed in with, if it is still one we offer. */
export function readLastProvider(): AuthProvider | null {
  try {
    const stored = window.localStorage.getItem(lastProviderStorageKey);
    return isAuthProvider(stored) ? stored : null;
  } catch {
    return null;
  }
}

export function rememberLastProvider(provider: AuthProvider): void {
  try {
    window.localStorage.setItem(lastProviderStorageKey, provider);
  } catch {
    // Storage can be unavailable (private windows, blocked site data); the page then shows every provider equally.
  }
}

/** Called once a sign-in has worked: a cancelled or failed one never makes a provider the last used. */
export function confirmPendingProvider(): void {
  try {
    const pending = window.sessionStorage.getItem(pendingProviderStorageKey);
    window.sessionStorage.removeItem(pendingProviderStorageKey);
    if (isAuthProvider(pending)) rememberLastProvider(pending);
  } catch {
    // As above: without storage nothing is remembered.
  }
}

export function providerLabel(provider: string): string {
  return (
    authProviders.find((candidate) => candidate.id === provider)?.label ??
    provider
  );
}

/**
 * Sends the browser through a provider sign-in. Auth endpoints are at root level (not under /api).
 */
export function startLogin(provider: AuthProvider, returnUrl: string): void {
  try {
    window.sessionStorage.setItem(pendingProviderStorageKey, provider);
  } catch {
    // Storage can be unavailable; the sign-in still works, but isn't remembered.
  }
  window.location.href = `/auth/${provider}/login?returnUrl=${encodeURIComponent(returnUrl)}`;
}

/**
 * Sends the signed-in user through a provider consent screen to attach that identity to their account.
 */
export function startLink(provider: AuthProvider, returnUrl: string): void {
  window.location.href = `/auth/${provider}/link?returnUrl=${encodeURIComponent(returnUrl)}`;
}

/**
 * Calls the API to log the current user out.
 */
export async function logout(): Promise<void> {
  const url = "/auth/logout";
  const res = await fetch(url, { method: "POST", credentials: "include" });
  if (!res.ok) {
    throw new HttpError(res.status, res.statusText, url);
  }
}
