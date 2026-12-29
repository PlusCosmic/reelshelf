import { Link, Navigate, Outlet, useRouterState } from "@tanstack/react-router";
import {
  IconFlag,
  IconToggleRight,
  IconLogout,
  IconScan,
  IconMicrophone,
  IconSettings,
  IconUserShield,
} from "@tabler/icons-react";
import { useState } from "react";
import {
  AppShell as UiAppShell,
  MenuItem,
  ProfileMenu,
  ThemeMenuItem,
  menuItemClass,
} from "@pluscosmic/ui";
import { UploadsProvider } from "@/components/AddClips/UploadsProvider";
import { UploadTray } from "@/components/AddClips/UploadTray";
import { BinProvider } from "@/components/Reelshelf/BinToast";
import { BrandLogo } from "@/components/Reelshelf/BrandLogo";
import { EmailOnboarding } from "@/components/Reelshelf/EmailOnboarding";
import { UsernameOnboarding } from "@/components/Reelshelf/UsernameOnboarding";
import { PlanMeter } from "@/components/Reelshelf/PlanMeter";
import { shellCopy } from "@/copy/shell";
import { useLogout, usePlan } from "@/hooks/queries";
import type { CurrentUser } from "@/shared/services/user";

/**
 * The signed-in app's chrome. The library is the one place to go, so the logo is the way home and there is
 * no navigation beside it. It is loaded lazily from the root route so the landing page, which is
 * all a signed-out visitor sees, doesn't wait on the upload machinery and the rest of the library.
 */
export function AppShell({ user }: { user: CurrentUser }) {
  // The plan is fetched only once the menu that shows it opens.
  const [profileMenuOpen, setProfileMenuOpen] = useState(false);
  const plan = usePlan(profileMenuOpen);
  const logout = useLogout();

  const adminLinks = [
    {
      to: "/legend-detection",
      icon: <IconScan size={16} />,
      label: shellCopy.profileMenu.legendDetection,
    },
    {
      to: "/clip-transcription",
      icon: <IconMicrophone size={16} />,
      label: shellCopy.profileMenu.transcription,
    },
    {
      to: "/admin/accounts",
      icon: <IconUserShield size={16} />,
      label: shellCopy.profileMenu.accounts,
    },
    {
      to: "/admin/flags",
      icon: <IconToggleRight size={16} />,
      label: shellCopy.profileMenu.flags,
    },
    {
      to: "/admin/reports",
      icon: <IconFlag size={16} />,
      label: shellCopy.profileMenu.reports,
    },
  ] as const;

  return (
    <UiAppShell
      className="rs-app"
      brand={
        <Link to="/" className="rs-brand" aria-label={shellCopy.brandLink}>
          <BrandLogo />
        </Link>
      }
      actions={
        <ProfileMenu
          name={user.globalName ?? user.username}
          src={user.avatar}
          onOpenChange={setProfileMenuOpen}
          header={plan.data ? <PlanMeter plan={plan.data} compact /> : null}
        >
          <Link to="/settings" className={menuItemClass} role="menuitem">
            <IconSettings size={16} />
            {shellCopy.profileMenu.settings}
          </Link>
          {user.isAdmin
            ? adminLinks.map((link) => (
                <Link
                  key={link.to}
                  to={link.to}
                  className={menuItemClass}
                  role="menuitem"
                >
                  {link.icon}
                  {link.label}
                </Link>
              ))
            : null}
          <ThemeMenuItem />
          <MenuItem onClick={() => logout.mutate()}>
            <IconLogout size={16} />
            {shellCopy.profileMenu.signOut}
          </MenuItem>
        </ProfileMenu>
      }
    >
      <UploadsProvider>
        <BinProvider>
          {user.needsOnboarding ? <GoToWelcome /> : null}
          {user.needsUsername ? (
            <UsernameOnboarding user={user} />
          ) : user.needsOnboarding ? (
            <EmailOnboarding user={user} />
          ) : (
            <Outlet />
          )}
        </BinProvider>
        <UploadTray />
      </UploadsProvider>
    </UiAppShell>
  );
}

/**
 * Moves a new account to /welcome, whose page is the step after the username and email ones shown here, carrying
 * the page it was headed for.
 */
function GoToWelcome() {
  const address = useRouterState({
    select: (state) => `${state.location.pathname}${state.location.searchStr}`,
  });
  if (/^\/welcome\/?(\?|$)/.test(address)) return null;
  return (
    <Navigate
      to="/welcome"
      search={address === "/" ? {} : { next: address }}
      replace
    />
  );
}
