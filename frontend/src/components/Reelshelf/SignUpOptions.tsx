import { ProviderIcon } from "@/components/Reelshelf/ProviderIcon";
import { signInCopy, signUpCopy } from "@/copy/signIn";
import {
  authProviders,
  defaultAuthProviders,
  startLogin,
  type AuthProvider,
} from "@/shared/services/auth";

/** The providers that add something to the app beyond signing in (the watch room, bringing clips over). */
const featuredProviders: readonly AuthProvider[] = ["discord", "twitch"];

/**
 * The sign-up page's heading and provider buttons: Discord and Twitch at full width, then the others side by side.
 * On a phone the others show only their logos, which is all there is room for.
 */
export function SignUpOptions({
  returnUrl,
  providers = defaultAuthProviders,
}: {
  returnUrl: string;
  providers?: readonly AuthProvider[];
}) {
  const offered = authProviders.filter((provider) =>
    providers.includes(provider.id),
  );
  const featured = offered.filter((provider) =>
    featuredProviders.includes(provider.id),
  );
  const others = offered.filter((provider) => !featured.includes(provider));

  return (
    <>
      <div>
        <span className="rs-eyebrow">{signUpCopy.eyebrow}</span>
        <h1 className="rs-display rs-signin-title">{signUpCopy.title}</h1>
      </div>

      <div className="rs-signin-providers">
        {featured.map((provider) => (
          <button
            key={provider.id}
            className="rs-provider-login rs-signin-provider"
            data-provider={provider.id}
            type="button"
            onClick={() => startLogin(provider.id, returnUrl)}
          >
            <ProviderIcon provider={provider.id} size={20} />
            {signInCopy.continueWith(provider.label)}
          </button>
        ))}

        {others.length > 0 ? (
          <>
            <p className="rs-signin-divider">{signUpCopy.otherProviders}</p>
            <div className="rs-signin-provider-icons">
              {others.map((provider) => (
                <button
                  key={provider.id}
                  className="rs-provider-login rs-signin-provider rs-signup-provider-other"
                  data-provider={provider.id}
                  type="button"
                  aria-label={signInCopy.continueWith(provider.label)}
                  title={signInCopy.continueWith(provider.label)}
                  onClick={() => startLogin(provider.id, returnUrl)}
                >
                  <ProviderIcon provider={provider.id} size={20} />
                  <span className="rs-signup-provider-text">
                    {signInCopy.continueWith(provider.label)}
                  </span>
                </button>
              ))}
            </div>
          </>
        ) : null}
      </div>
    </>
  );
}
