import { UsernameField } from "@/components/Reelshelf/UsernameField";
import type { CurrentUser } from "@/shared/services/user";
import { commonCopy } from "@/copy/common";
import { settingsCopy } from "@/copy/settings";

const copy = settingsCopy.usernameOnboarding;

/**
 * First-sign-in step: keep the suggested username (the Discord or Twitch one, or one made from the account's name)
 * or pick another. The email step follows.
 */
export function UsernameOnboarding({ user }: { user: CurrentUser }) {
  return (
    <section className="rs-section rs-onboarding">
      <div className="rs-onboarding-card">
        <h1 className="rs-display rs-h1">{copy.title}</h1>
        <UsernameField
          initialUsername={user.username}
          submitLabel={commonCopy.continue}
        />
      </div>
    </section>
  );
}
