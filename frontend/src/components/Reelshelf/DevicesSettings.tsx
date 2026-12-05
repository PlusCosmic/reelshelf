import { DeviceList } from "@/components/Reelshelf/DeviceList";
import { settingsCopy } from "@/copy/settings";
import { useFeature } from "@/hooks/featureFlags.queries";

const copy = settingsCopy.sections.devices;

/**
 * Settings → Devices, with the desktop-uploader or mobile-app flag: the desktop apps and phones signed in to the
 * account. The uploader's Store link stays with the desktop-uploader flag.
 */
export function DevicesSettings() {
  const desktopUploader = useFeature("desktop-uploader");
  const mobileApp = useFeature("mobile-app");
  if (!desktopUploader && !mobileApp) return null;

  return (
    <div className="rs-settings-section">
      <h2 className="rs-eyebrow">{copy.title}</h2>
      <p className="rs-sidebar-copy">{copy.copy(mobileApp)}</p>
      <DeviceList showUploaderLink={desktopUploader} />
    </div>
  );
}
