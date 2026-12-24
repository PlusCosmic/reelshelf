import { Link } from "@tanstack/react-router";
import { createContext, useContext } from "react";
import { BrandLogo } from "@/components/Reelshelf/BrandLogo";
import { commonCopy } from "@/copy/common";
import { pageTitlesCopy } from "@/copy/pageTitles";
import { shellCopy } from "@/copy/shell";
import { usePageTitle } from "@/shared/hooks/usePageTitle";

/** True inside the signed-in app's chrome, so the view below knows whether it needs a page of its own. */
export const InsideApp = createContext(false);

/**
 * An address nothing lives at. The router shows this in place of a page, which may be inside the app's
 * chrome or not: the address can be unknown outright, or run on past a page that exists.
 */
export function NotFound() {
  // The address can run on past a page that exists, and the tab would otherwise carry that page's name.
  usePageTitle(pageTitlesCopy.notFound);
  if (!useContext(InsideApp)) return <NotFoundPage />;

  return (
    <section className="rs-public-state">
      <h1 className="rs-display rs-h2">{shellCopy.notFound.title}</h1>
      <p>{shellCopy.notFound.note}</p>
      <Link to="/" className="rs-primary">
        {shellCopy.notFound.library}
      </Link>
    </section>
  );
}

/** The same as a page of its own, like the other public pages. */
export function NotFoundPage() {
  return (
    <main className="rs-public-page">
      <header className="rs-public-header">
        <Link to="/" className="rs-brand" aria-label={commonCopy.brand}>
          <BrandLogo />
        </Link>
      </header>
      <section className="rs-public-state">
        <h1 className="rs-display rs-h2">{shellCopy.notFound.title}</h1>
        <p>{shellCopy.notFound.note}</p>
        <Link to="/" className="rs-primary">
          {commonCopy.goToFrontPage}
        </Link>
      </section>
    </main>
  );
}
