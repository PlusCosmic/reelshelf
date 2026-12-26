import {
  createFileRoute,
  useNavigate,
  useRouter,
} from "@tanstack/react-router";
import { useEffect, useState } from "react";
import { describeLinkResult } from "@/components/Reelshelf/LinkedAccounts";
import { WelcomeOffers } from "@/components/Reelshelf/WelcomeOffers";
import { safeNextPath } from "@/shared/utils/nextPath";

type WelcomeSearch = {
  linked?: string;
  link_error?: string;
  /** Where the new account was headed when it signed up: a path on this site, such as /device?code=... */
  next?: string;
};

export const Route = createFileRoute("/welcome")({
  component: WelcomeRoute,
  validateSearch: (search: Record<string, unknown>): WelcomeSearch => ({
    linked: typeof search.linked === "string" ? search.linked : undefined,
    link_error:
      typeof search.link_error === "string" ? search.link_error : undefined,
    next: safeNextPath(search.next),
  }),
});

/** Where the first-sign-in steps happen. The app's shell asks for the username and email before showing this one. */
function WelcomeRoute() {
  const { linked, link_error, next } = Route.useSearch();
  const navigate = useNavigate();
  const router = useRouter();
  // A failed link is worth explaining; a finished one shows on its card. Kept in state so it survives cleaning the
  // address, which happens right away so a refresh doesn't repeat it.
  const [notice] = useState(() => describeLinkResult({ link_error }));

  useEffect(() => {
    if (linked || link_error) {
      void navigate({ to: "/welcome", search: { next }, replace: true });
    }
  }, [navigate, linked, link_error, next]);

  return (
    <WelcomeOffers
      notice={notice}
      next={next}
      onDone={() => router.history.replace(next ?? "/")}
    />
  );
}
