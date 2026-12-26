import { EmailField } from "@/components/Reelshelf/EmailField";
import type { CurrentUser } from "@/shared/services/user";
import { commonCopy } from "@/copy/common";
import { settingsCopy } from "@/copy/settings";

const copy = settingsCopy.onboarding;

/**
 * First-sign-in step: confirm where account mail should go. The address a provider reported is
 * prefilled; the user can change it, but every account needs one, so there is no skipping it. Accounts
 * that skipped it before it was required are asked again.
 */
export function EmailOnboarding({ user }: { user: CurrentUser }) {
  return (
    <section className="rs-section rs-onboarding">
      <div className="rs-onboarding-card">
        <h1 className="rs-display rs-h1">{copy.title}</h1>
        <p className="rs-sidebar-copy">{copy.copy}</p>
        <EmailField
          initialEmail={user.suggestedEmail}
          submitLabel={commonCopy.continue}
        />
      </div>
    </section>
  );
}
