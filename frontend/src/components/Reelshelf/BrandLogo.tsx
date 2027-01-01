import { commonCopy } from "@/copy/common";
import {
  brandLogoBareViewBox,
  brandLogoBookRects,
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
 * The Reelshelf SVG mark. Pass `tile={false}` for the bare books-and-shelf mark without its coloured tile
 * background (for example, as the "All games" icon in the shelf bar).
 */
export function BrandLogoMark({
  tile = true,
  className,
}: {
  tile?: boolean;
  className?: string;
}) {
  const rects = tile ? brandLogoRects : brandLogoBookRects;
  const classes = [
    "rs-brand-logo-mark",
    tile ? null : "bare",
    className ?? null,
  ]
    .filter(Boolean)
    .join(" ");

  return (
    <svg
      className={classes}
      viewBox={tile ? brandLogoViewBox : brandLogoBareViewBox}
      aria-hidden="true"
    >
      {rects.map((rect, index) => renderRect(rect, `r-${index}`))}
      <g transform={brandLogoTiltedTransform}>
        {brandLogoTiltedRects.map((rect, index) =>
          renderRect(rect, `t-${index}`),
        )}
      </g>
      {renderRect(brandLogoShelfRect, "shelf")}
    </svg>
  );
}

/**
 * The Reelshelf tile beside the wordmark; `.rs-brand-logo-mark` lifts the tile in dark theme so it stays visible.
 * Leave the wordmark out where the name is already written beside it.
 */
export function BrandLogo({ wordmark = true }: { wordmark?: boolean }) {
  return (
    <span className="rs-brand-logo" aria-hidden="true">
      <BrandLogoMark />
      {wordmark ? (
        <span className="rs-brand-logo-word">{commonCopy.brand}</span>
      ) : null}
    </span>
  );
}
