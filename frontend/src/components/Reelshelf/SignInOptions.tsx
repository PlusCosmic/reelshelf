import { useState } from "react";
import { ProviderIcon } from "@/components/Reelshelf/ProviderIcon";
import { signInCopy } from "@/copy/signIn";
import {
  authProviders,
  defaultAuthProviders,
  readLastProvider,
  startLogin,
  type AuthProvider,
} from "@/shared/services/auth";

/**
 * The sign-in page's heading and provider buttons. A first visit lists every offered provider as a full-width button;
 * a browser that has signed in before offers its last provider first (while still offered) and the others as a row of
 * logos.
 */
export function SignInOptions({
  returnUrl,
  providers = defaultAuthProviders,
}: {
  returnUrl: string;
  providers?: readonly AuthProvider[];
}) {
  const [lastProvider] = useState(readLastProvider);
  const offered = authProviders.filter((provider) =>
    providers.includes(provider.id),
  );
  const last = offered.find((provider) => provider.id === lastProvider);
  const others = offered.filter((provider) => provider !== last);
  const signIn = (provider: AuthProvider) => startLogin(provider, returnUrl);

  return (
    <>
      <div>
        <span className="rs-eyebrow">
          {last ? signInCopy.returningEyebrow : signInCopy.eyebrow}
        </span>
        <h1 className="rs-display rs-signin-title">{signInCopy.title}</h1>
      </div>

      {last ? (
        <div className="rs-signin-providers">
          <button
            className="rs-provider-login rs-signin-provider rs-signin-provider-last"
            data-provider={last.id}
            type="button"
            onClick={() => signIn(last.id)}
          >
            <span className="rs-signin-provider-label">
              <ProviderIcon provider={last.id} size={20} />
              <span className="rs-signin-provider-text">
                {signInCopy.continueWith(last.label)}
              </span>
            </span>
            <span className="rs-signin-last-used">{signInCopy.lastUsed}</span>
          </button>

          <p className="rs-signin-divider">{signInCopy.otherProviders}</p>

          <div className="rs-signin-provider-icons">
            {others.map((provider) => (
              <button
                key={provider.id}
                className="rs-provider-login rs-signin-provider rs-signin-provider-icon"
                data-provider={provider.id}
                type="button"
                aria-label={signInCopy.continueWith(provider.label)}
                title={signInCopy.continueWith(provider.label)}
                onClick={() => signIn(provider.id)}
              >
                <ProviderIcon provider={provider.id} size={20} />
              </button>
            ))}
          </div>
        </div>
      ) : (
        <div className="rs-signin-providers">
          {offered.map((provider) => (
            <button
              key={provider.id}
              className="rs-provider-login rs-signin-provider"
              data-provider={provider.id}
              type="button"
              onClick={() => signIn(provider.id)}
            >
              <ProviderIcon provider={provider.id} size={20} />
              {signInCopy.continueWith(provider.label)}
            </button>
          ))}
        </div>
      )}
    </>
  );
}
