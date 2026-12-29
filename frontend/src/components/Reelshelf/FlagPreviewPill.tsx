import { Link } from "@tanstack/react-router";
import { shellCopy } from "@/copy/shell";
import { useCurrentUser } from "@/hooks/auth.queries";
import {
  useClearFlagPreview,
  useFlagPreview,
} from "@/hooks/flagPreview.queries";
import type { FlagPreview } from "@/shared/services/flagPreview";

const copy = shellCopy.flagPreview;

/** Says on every page, signed in or out, that this browser is previewing flags. Nothing at all for anyone else. */
export function FlagPreviewPill() {
  const { data: preview } = useFlagPreview();
  return preview?.active ? <ActivePreview preview={preview} /> : null;
}

// Apart from the check above, so the session is only looked up here for a browser that is previewing.
function ActivePreview({ preview }: { preview: FlagPreview }) {
  const { data: user } = useCurrentUser();
  const clear = useClearFlagPreview();

  return (
    <aside className="rs-flag-preview" aria-label={copy.label}>
      <span className="rs-flag-preview-title">{copy.title}</span>
      <span className="rs-flag-preview-detail">
        {clear.isError
          ? copy.clearFailed
          : copy.detail(Object.keys(preview.overrides).length, preview.device)}
      </span>
      {user?.isAdmin ? (
        <Link to="/admin/flags" className="rs-flag-preview-action">
          {copy.change}
        </Link>
      ) : null}
      <button
        type="button"
        className="rs-flag-preview-action"
        disabled={clear.isPending}
        onClick={() => clear.mutate()}
      >
        {copy.clear}
      </button>
    </aside>
  );
}
