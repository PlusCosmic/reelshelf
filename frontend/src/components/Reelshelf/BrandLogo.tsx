import { commonCopy } from "@/copy/common";
import {
  brandLogoRects,
  brandLogoShelfRect,
  brandLogoTiltedRects,
  brandLogoTiltedTransform,
  brandLogoViewBox,
  type BrandLogoRect,
} from "@/shared/utils/brandLogoMark";

function renderRect(rect: BrandLogoRect, key: string) {
  return (
    <rect
      key={key}
      className={rect.className}
      x={rect.x}
      y={rect.y}
      width={rect.width}
      height={rect.height}
      rx={rect.rx}
    />
  );
}

/**
 * The Reelshelf tile beside the wordmark; `.rs-brand-logo-mark` lifts the tile in dark theme so it stays visible.
 * Leave the wordmark out where the name is already written beside it.
 */
export function BrandLogo({ wordmark = true }: { wordmark?: boolean }) {
  return (
    <span className="rs-brand-logo" aria-hidden="true">
      <svg className="rs-brand-logo-mark" viewBox={brandLogoViewBox}>
        {brandLogoRects.map((rect, index) => renderRect(rect, `r-${index}`))}
        <g transform={brandLogoTiltedTransform}>
          {brandLogoTiltedRects.map((rect, index) =>
            renderRect(rect, `t-${index}`),
          )}
        </g>
        {renderRect(brandLogoShelfRect, "shelf")}
      </svg>
      {wordmark ? (
        <span className="rs-brand-logo-word">{commonCopy.brand}</span>
      ) : null}
    </span>
  );
}
