import { useMemo, useState, type ReactNode } from "react";
import { Link } from "@tanstack/react-router";
import {
  IconArrowRight,
  IconMoon,
  IconPlayerPause,
  IconPlayerPlay,
  IconSun,
} from "@tabler/icons-react";
import { commonCopy } from "@/copy/common";
import { landingCopy } from "@/copy/landing";
import { useAuthProviders } from "@/hooks/auth.queries";
import { useLandingShelf } from "@/hooks/landingShelf.queries";
import { Bookcase, BookcaseFooter } from "./Bookcase";
import { BrandLogo } from "./BrandLogo";
import {
  FolderDrawing,
  PaperPlaneDrawing,
  ReferenceBookDrawing,
  TelevisionDrawing,
} from "./LandingDrawings";
import {
  builtInShelf,
  shelfCycleMs,
  shelfFromPopularGames,
} from "./landingShelf";
import { useShelfCycle } from "./useShelfCycle";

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

/** Keep one selection of popular games for the visit, starting with the middle book facing out. */
function LandingHero() {
  const { data } = useLandingShelf();
  const [shelf] = useState(() => {
    const popular = shelfFromPopularGames(data?.games ?? []);
    const books = popular.length > 0 ? popular : builtInShelf;
    return books.map((book) => ({ ...book, unviewedCount: 0 }));
  });
  const ids = useMemo(() => shelf.map((book) => book.id), [shelf]);
  const cycle = useShelfCycle(ids, shelfCycleMs, {
    openingIndex: Math.floor(ids.length / 2),
    reducedMotion: "pause",
  });

  return (
    <>
      <div className="rs-front-hero">
        <section className="rs-front-intro">
          <h1 className="rs-display">{copy.title}</h1>
          <p className="rs-front-copy">{copy.copy}</p>
          <StartShelfLink />
          <FreeOffer />
        </section>
        <div className="rs-front-shelf" {...cycle.holdProps}>
          <Bookcase
            wooden
            illustration={landingCopy.shelfDemo.label}
            shelf={shelf}
            selectedId={cycle.selectedId}
          />
        </div>
      </div>
      <BookcaseFooter>
        {cycle.canMove ? (
          <button
            type="button"
            className="rs-front-shelf-toggle"
            onClick={cycle.toggleStopped}
          >
            <span aria-hidden="true">
              {cycle.stopped ? (
                <IconPlayerPlay size={15} />
              ) : (
                <IconPlayerPause size={15} />
              )}
            </span>
            {cycle.stopped ? copy.resumeShelf : copy.pauseShelf}
          </button>
        ) : null}
      </BookcaseFooter>
    </>
  );
}

export function RefreshedLandingPage({
  theme,
  onToggleTheme,
}: {
  theme?: "light" | "dark";
  onToggleTheme?: () => void;
}) {
  const nextTheme = theme === "dark" ? "light" : "dark";
  const { data: authProviders } = useAuthProviders();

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
        <LandingHero />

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

        <section className="rs-front-faq" aria-labelledby="rs-front-faq">
          <div>
            <span className="rs-front-drawing">
              <ReferenceBookDrawing />
            </span>
            <h2 id="rs-front-faq" className="rs-display">
              {copy.faq.title}
            </h2>
          </div>
          <div>
            {copy.faq.items.map(({ question, answer }, index) => (
              <details key={question} open={index === 0}>
                <summary>{question}</summary>
                <p>{answer}</p>
              </details>
            ))}
          </div>
        </section>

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
