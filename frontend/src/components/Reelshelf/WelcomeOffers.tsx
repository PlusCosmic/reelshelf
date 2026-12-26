import { Notice } from "@pluscosmic/ui";
import { IconCheck } from "@tabler/icons-react";
import { type LinkNotice } from "@/components/Reelshelf/LinkedAccounts";
import { ProviderIcon } from "@/components/Reelshelf/ProviderIcon";
import { commonCopy } from "@/copy/common";
import { settingsCopy } from "@/copy/settings";
import { useLinkedIdentities } from "@/hooks/queries";
import { providerLabel, startLink } from "@/shared/services/auth";
import { returnUrlWithNext } from "@/shared/utils/nextPath";

const copy = settingsCopy.welcome;
const linkCopy = settingsCopy.linkedAccounts;
const offered = ["discord", "twitch"] as const;

/**
 * The last first-sign-in step: what Discord and Twitch each add, and a button to link whichever isn't yet. Linking
 * leaves for the provider and comes back to this page.
 */
export function WelcomeOffers({
  notice,
  next,
  onDone,
}: {
  notice: LinkNotice | null;
  /** The page they were on their way to when they signed up, if any. */
  next?: string;
  onDone: () => void;
}) {
  const identities = useLinkedIdentities();
  const isLinked = (provider: string) =>
    identities.data?.some((identity) => identity.provider === provider) ??
    false;
  const allLinked = offered.every(isLinked);

  return (
    <section className="rs-section rs-onboarding">
      <div className="rs-onboarding-card rs-welcome-card">
        <h1 className="rs-display rs-h1">{copy.title}</h1>

        {notice ? (
          <Notice compact tone={notice.tone}>
            {notice.text}
          </Notice>
        ) : null}
        {identities.isError ? (
          <Notice compact tone="error">
            {linkCopy.loadFailed}
          </Notice>
        ) : null}

        <div className="rs-welcome-offers">
          {offered.map((provider) => (
            <article className="rs-welcome-offer" key={provider}>
              <h2 className="rs-display">{copy.offers[provider].title}</h2>
              <p>{copy.offers[provider].copy}</p>
              <div className="rs-welcome-action">
                {isLinked(provider) ? (
                  <span className="rs-welcome-linked">
                    <IconCheck size={18} aria-hidden="true" />
                    {copy.linked(providerLabel(provider))}
                  </span>
                ) : identities.data ? (
                  <button
                    className="rs-provider-login rs-signin-provider"
                    data-provider={provider}
                    type="button"
                    onClick={() =>
                      startLink(provider, returnUrlWithNext("/welcome", next))
                    }
                  >
                    <ProviderIcon provider={provider} size={20} />
                    {linkCopy.link(providerLabel(provider))}
                  </button>
                ) : null}
              </div>
            </article>
          ))}
        </div>

        <div className="rs-welcome-done">
          {allLinked ? (
            <button className="rs-primary" type="button" onClick={onDone}>
              {next ? commonCopy.continue : copy.openShelf}
            </button>
          ) : (
            <>
              <button className="rs-secondary" type="button" onClick={onDone}>
                {copy.notNow}
              </button>
              <span className="rs-welcome-later">{copy.later}</span>
            </>
          )}
        </div>
      </div>
    </section>
  );
}
