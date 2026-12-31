import { useMemo, useState, type ReactNode } from "react";
import { Link } from "@tanstack/react-router";
import { IconArrowRight, IconMoon, IconSun } from "@tabler/icons-react";
import { commonCopy } from "@/copy/common";
import { landingCopy } from "@/copy/landing";
import { useAuthProviders } from "@/hooks/auth.queries";
import { useLandingShelf } from "@/hooks/landingShelf.queries";
import { Bookcase } from "./Bookcase";
import { BrandLogo } from "./BrandLogo";
import { GameBanner } from "./GameBanner";
import {
  FolderDrawing,
  PaperPlaneDrawing,
  TelevisionDrawing,
} from "./LandingDrawings";
import {
  builtInShelf,
  exampleClips,
  middleBook,
  shelfFromPopularGames,
  withNewClips,
  type LandingBook,
} from "./landingShelf";
import { ClipRowContent } from "./primitives/ClipRowContent";
import { FilmstripHeadingLine } from "./primitives/FilmstripHeadingLine";
import { filmstripItems } from "./primitives/filmstripItems";
import { categoryForClip } from "./reelshelf-model";

const copy = landingCopy.refreshed;

function StartShelfLink() {
  return (
    <Link to="/sign-up" className="rs-landing-cta-button">
      {landingCopy.hero.cta}
      <IconArrowRight size={18} aria-hidden="true" />
    </Link>
  );
}

function FreeOffer() {
  return (
    <p className="rs-front-free">
      {copy.free} <span>{copy.noCard}</span>
    </p>
  );
}

const ways: Array<{
  key: Exclude<keyof typeof copy.how, "title">;
  drawing: ReactNode;
}> = [
  { key: "folder", drawing: <FolderDrawing /> },
  { key: "link", drawing: <PaperPlaneDrawing /> },
  { key: "discord", drawing: <TelevisionDrawing /> },
];

/** The clips under the shelf, set out as the library sets them out. They are examples, so nothing in them opens. */
function ExampleClips({
  shelf,
  selectedId,
}: {
  shelf: LandingBook[];
  selectedId: string | null;
}) {
  const [now] = useState(() => new Date());
  const items = useMemo(
    () => filmstripItems(exampleClips(shelf, selectedId, now), "night"),
    [shelf, selectedId, now],
  );
  return (
    <div className="rs-filmstrip">
      {items.map((item) =>
        item.kind === "heading" ? (
          <FilmstripHeadingLine key={item.key} heading={item} />
        ) : (
          <div
            key={item.clip.clipId}
            className={`rs-row${selectedId ? " no-game" : ""}`}
          >
            <ClipRowContent
              clip={item.clip}
              category={categoryForClip(item.clip, shelf)}
              showGame={!selectedId}
              stage={{ kind: "ready" }}
            />
          </div>
        ),
      )}
    </div>
  );
}

/** A note in the margin pointing at the shelf, until a book has been picked. */
function ShelfHint() {
  return (
    <div className="rs-front-hint" aria-hidden="true">
      <svg viewBox="0 0 70 50">
        <path d="M65 3C48 4 25 12 23 24C21 33 39 28 35 21C30 12 10 27 5 42M3 30L4 44L16 37" />
      </svg>
      <span>{copy.hint}</span>
    </div>
  );
}

/**
 * The signed-out front page: a shelf of today's popular games to pull books from, opening on the same banner and rows
 * as the library. It picks a different dozen on each visit.
 */
export function RefreshedLandingPage({
  theme,
  onToggleTheme,
}: {
  theme?: "light" | "dark";
  onToggleTheme?: () => void;
}) {
  const nextTheme = theme === "dark" ? "light" : "dark";
  const { data: authProviders } = useAuthProviders();
  const { data } = useLandingShelf();
  const [shelf] = useState(() => {
    const popular = shelfFromPopularGames(data?.games ?? []);
    return withNewClips(popular.length > 0 ? popular : builtInShelf);
  });
  const [selectedId, setSelectedId] = useState<string | null>(
    () => middleBook(shelf)?.id ?? null,
  );
  const [picked, setPicked] = useState(false);
  const selected = shelf.find((book) => book.id === selectedId);

  const pick = (id: string | null) => {
    setSelectedId(id);
    setPicked(true);
  };

  return (
    <div className="rs-landing rs-front">
      <header className="rs-front-header">
        <div className="rs-brand" aria-label={commonCopy.brand}>
          <BrandLogo />
        </div>
        <div className="rs-landing-header-actions">
          {onToggleTheme ? (
            <button
              className="rs-front-theme"
              type="button"
              onClick={onToggleTheme}
              aria-label={commonCopy.switchTheme(nextTheme)}
              title={commonCopy.switchTheme(nextTheme)}
            >
              {theme === "dark" ? (
                <IconSun size={20} />
              ) : (
                <IconMoon size={20} />
              )}
            </button>
          ) : null}
          <Link to="/sign-in" className="rs-front-signin">
            {landingCopy.signIn}
          </Link>
        </div>
      </header>

      <main>
        <div className="rs-front-hero">
          <section className="rs-front-intro">
            <h1 className="rs-display">{copy.title}</h1>
            <p className="rs-front-copy">{copy.copy}</p>
            <StartShelfLink />
            <FreeOffer />
          </section>
          <div className="rs-front-shelf">
            {picked ? null : <ShelfHint />}
            <Bookcase
              wooden
              shelf={shelf}
              selectedId={selectedId}
              onSelect={(game) => pick(game.id)}
              onPutBack={() => pick(null)}
            />
          </div>
        </div>

        <div className="rs-front-body">
          <section aria-label={landingCopy.example.label}>
            {selected ? (
              <GameBanner
                key={selected.id}
                heading="h2"
                game={selected}
                totals={{
                  clipCount: selected.clipCount,
                  durationSeconds: selected.durationSeconds,
                  storageBytes: 0,
                }}
              />
            ) : null}
            <ExampleClips shelf={shelf} selectedId={selectedId} />
          </section>

          <section className="rs-front-how" aria-labelledby="rs-front-how">
            <h2 id="rs-front-how" className="rs-display">
              {copy.how.title}
            </h2>
            <ul>
              {ways.map(({ key, drawing }) => (
                <li key={key}>
                  <span className="rs-front-drawing">{drawing}</span>
                  <div>
                    <h3 className="rs-display">{copy.how[key].title}</h3>
                    <p>{copy.how[key].copy}</p>
                  </div>
                </li>
              ))}
            </ul>
          </section>
        </div>

        <section
          className="rs-front-closing"
          aria-labelledby="rs-front-closing"
        >
          <h2 className="rs-display" id="rs-front-closing">
            {landingCopy.closing.title}
          </h2>
          <FreeOffer />
          <StartShelfLink />
          <p className="rs-front-providers">
            {copy.signInWith(authProviders?.includes("apple") ?? false)}
          </p>
        </section>
      </main>

      <footer className="rs-front-footer">
        <span className="rs-landing-footer-copyright">
          <BrandLogo wordmark={false} />
          {copy.copyright(new Date().getFullYear())}
        </span>
        <nav
          className="rs-landing-footer-links"
          aria-label={commonCopy.legalNav}
        >
          <Link to="/privacy">{landingCopy.footer.privacy}</Link>
          <Link to="/terms">{landingCopy.footer.terms}</Link>
        </nav>
      </footer>
    </div>
  );
}
