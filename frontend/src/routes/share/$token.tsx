import { Link, createFileRoute } from "@tanstack/react-router";
import { useEffect } from "react";
import { BrandLogo } from "@/components/Reelshelf/BrandLogo";
import { ReportClip } from "@/components/Reelshelf/ReportClip";
import { ClipVideoPlayer } from "@/components/Video/ClipVideoPlayer";
import { commonCopy } from "@/copy/common";
import { shareCopy } from "@/copy/share";
import { useSharedClip } from "@/hooks/queries";
import { usePageTitle } from "@/shared/hooks/usePageTitle";
import { ApiError } from "@/shared/services/apiError";
import {
  formatDate,
  formatDuration,
} from "@/components/Reelshelf/reelshelf-model";

export const Route = createFileRoute("/share/$token")({
  component: SharedClipRoute,
});

function SharedClipRoute() {
  const { token } = Route.useParams();
  const { data: clip, isLoading, isError, error } = useSharedClip(token);
  usePageTitle(clip?.title);

  useEffect(() => {
    const existing = document.querySelector<HTMLMetaElement>(
      'meta[name="robots"]',
    );
    const meta = existing ?? document.createElement("meta");
    meta.name = "robots";
    meta.content = "noindex,nofollow";
    if (!existing) document.head.appendChild(meta);

    return () => {
      if (!existing) meta.remove();
    };
  }, []);

  return (
    <main className="rs-public-page">
      <header className="rs-public-header">
        <Link to="/" className="rs-brand" aria-label={commonCopy.brand}>
          <BrandLogo />
        </Link>
      </header>

      {isLoading ? (
        <section className="rs-public-state" aria-live="polite">
          <span className="rs-spinner" aria-hidden="true" />
          <p>{shareCopy.loading}</p>
        </section>
      ) : null}

      {isError ? <SharedClipError error={error} /> : null}

      {clip ? (
        <section className="rs-public-player-wrap">
          <div className="rs-player rs-public-player">
            <ClipVideoPlayer
              sources={clip.sources}
              poster={clip.thumbnailUrl ?? undefined}
              title={clip.title}
              className="rs-player-frame"
            />
          </div>
          <div className="rs-public-details">
            <h1 className="rs-display rs-h2">{clip.title}</h1>
            <div className="rs-meta rs-player-meta">
              <strong>{clip.game}</strong>
              <span>{formatDuration(clip.durationSeconds)}</span>
              <span>{formatDate(clip.uploadedAt)}</span>
            </div>
            <ReportClip token={token} />
          </div>
        </section>
      ) : null}
    </main>
  );
}

function SharedClipError({ error }: { error: unknown }) {
  const message =
    error instanceof ApiError && error.kind === "not-found"
      ? shareCopy.unavailable
      : shareCopy.loadFailed;

  return (
    <section className="rs-public-state" aria-live="polite">
      <h1 className="rs-display rs-h2">{message}</h1>
      <Link to="/" className="rs-secondary">
        {commonCopy.goToFrontPage}
      </Link>
    </section>
  );
}
