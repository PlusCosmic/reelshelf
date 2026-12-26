/** Only a path on this site, never another origin ("//evil.example" or "/\\evil.example"). */
export function safeNextPath(next: unknown): string | undefined {
  return typeof next === "string" &&
    next.startsWith("/") &&
    !next.startsWith("//") &&
    !next.startsWith("/\\")
    ? next
    : undefined;
}

/** This site's address for a page that carries where to go afterwards, for a provider to send the browser back to. */
export function returnUrlWithNext(path: string, next?: string): string {
  return `${window.location.origin}${path}${
    next ? `?next=${encodeURIComponent(next)}` : ""
  }`;
}
