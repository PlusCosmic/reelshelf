/**
 * Shared SVG geometry for the Reelshelf brand mark so both the React app (`BrandLogo.tsx`)
 * and the Effect UI Discord Activity (`components/Activity/icons.ts`) render from one source.
 */
export interface BrandLogoRect {
  readonly className: "tile" | "book-dark" | "book-light" | "band" | "shelf";
  readonly x?: string;
  readonly y?: string;
  readonly width: string;
  readonly height: string;
  readonly rx?: string;
}

export const brandLogoViewBox = "0 0 512 512";

/** Tight viewBox around the books and shelf plank, used when the logo stands without its tile. */
export const brandLogoBareViewBox = "58 108 394 320";

export const brandLogoTileRect: BrandLogoRect = {
  className: "tile",
  width: "512",
  height: "512",
  rx: "44",
};

export const brandLogoBookRects: ReadonlyArray<BrandLogoRect> = [
  {
    className: "book-dark",
    x: "98",
    y: "156",
    width: "92",
    height: "228",
    rx: "12",
  },
  { className: "band", x: "98", y: "188", width: "92", height: "8" },
  { className: "band", x: "98", y: "216", width: "92", height: "8" },
  { className: "band", x: "98", y: "350", width: "92", height: "8" },
  {
    className: "book-light",
    x: "206",
    y: "108",
    width: "92",
    height: "276",
    rx: "12",
  },
  { className: "band", x: "206", y: "140", width: "92", height: "8" },
  { className: "band", x: "206", y: "168", width: "92", height: "8" },
  { className: "band", x: "206", y: "350", width: "92", height: "8" },
];

export const brandLogoRects: ReadonlyArray<BrandLogoRect> = [
  brandLogoTileRect,
  ...brandLogoBookRects,
];

export const brandLogoTiltedTransform = "translate(373 271) rotate(-11.3)";

export const brandLogoTiltedRects: ReadonlyArray<BrandLogoRect> = [
  {
    className: "book-dark",
    x: "-40",
    y: "-106",
    width: "80",
    height: "212",
    rx: "12",
  },
  { className: "band", x: "-40", y: "-70", width: "80", height: "8" },
  { className: "band", x: "-40", y: "-42", width: "80", height: "8" },
];

export const brandLogoShelfRect: BrandLogoRect = {
  className: "shelf",
  x: "58",
  y: "394",
  width: "394",
  height: "34",
  rx: "17",
};
