import { IconShare3 } from "@tabler/icons-react";
import { libraryCopy } from "@/copy/library";

export function SharedIndicator({ compact = false }: { compact?: boolean }) {
  if (compact) {
    return (
      <span
        className="rs-shared-indicator compact"
        title={libraryCopy.shared}
        aria-label={libraryCopy.shared}
      >
        <IconShare3 size={13} />
      </span>
    );
  }

  return (
    <span className="rs-shared-indicator">
      <IconShare3 size={13} />
      {libraryCopy.shared}
    </span>
  );
}
