import { useState, type FormEvent } from "react";
import {
  Badge,
  Button,
  Field,
  Input,
  Notice,
  SegmentedControl,
} from "@pluscosmic/ui";
import { adminCopy } from "@/copy/admin";
import { commonCopy } from "@/copy/common";
import { formatDate } from "@/components/Reelshelf/reelshelf-model";
import { useCurrentUser } from "@/hooks/auth.queries";
import { useFeatures } from "@/hooks/featureFlags.queries";
import {
  useClearFlagPreview,
  useFlagPreview,
  useSetFlagPreview,
} from "@/hooks/flagPreview.queries";
import {
  featureFlagKeys,
  isFeatureOn,
  type FeatureFlagKey,
} from "@/shared/services/featureFlags";
import {
  maxPreviewDeviceLength,
  type FlagOverrides,
  type FlagPreview,
} from "@/shared/services/flagPreview";

const copy = adminCopy.flags;

const choices = ["default", "on", "off"] as const;
type Choice = (typeof choices)[number];

const choiceOptions = choices.map((value) => ({
  value,
  label: copy.choices[value],
}));

function choiceIn(overrides: FlagOverrides, key: FeatureFlagKey): Choice {
  const fixed = overrides[key];
  return fixed === undefined ? "default" : fixed ? "on" : "off";
}

/** Admins fix flags on or off in this browser alone (/admin/flags). */
export function AdminFlagsPage() {
  const { data: user, isLoading } = useCurrentUser();

  if (isLoading)
    return <div className="rs-section rs-empty">{commonCopy.loading}</div>;
  if (!user?.isAdmin)
    return <div className="rs-section rs-empty">{copy.adminsOnly}</div>;
  return <AdminFlags />;
}

function AdminFlags() {
  const { data: preview, isError } = useFlagPreview();

  return (
    <div className="rs-legend-page">
      <header className="rs-legend-header">
        <div>
          <div className="rs-eyebrow">{copy.eyebrow}</div>
          <h1 className="rs-display rs-h2">{copy.title}</h1>
          <p className="rs-flags-intro">{copy.intro}</p>
        </div>
      </header>
      {preview ? (
        // Starts again from what the API holds whenever that changes, such as on Clear or in another tab.
        <FlagsForm key={JSON.stringify(preview)} preview={preview} />
      ) : isError ? (
        <p className="rs-legend-error">{copy.loadFailed}</p>
      ) : (
        <p className="rs-meta">{commonCopy.loading}</p>
      )}
    </div>
  );
}

function FlagsForm({ preview }: { preview: FlagPreview }) {
  const { data: enabled } = useFeatures();
  const [overrides, setOverrides] = useState<FlagOverrides>(preview.overrides);
  const [device, setDevice] = useState(preview.device ?? "");
  const save = useSetFlagPreview();
  const clear = useClearFlagPreview();
  const busy = save.isPending || clear.isPending;
  const error = save.error ?? clear.error;

  const changed =
    device.trim() !== (preview.device ?? "") ||
    featureFlagKeys.some((key) => overrides[key] !== preview.overrides[key]);

  function choose(key: FeatureFlagKey, choice: Choice) {
    setOverrides((current) => {
      const next = { ...current };
      if (choice === "default") delete next[key];
      else next[key] = choice === "on";
      return next;
    });
  }

  function onSubmit(event: FormEvent) {
    event.preventDefault();
    if (!changed || busy) return;
    clear.reset();
    save.mutate({ overrides, device });
  }

  return (
    <form className="rs-flags-form" onSubmit={onSubmit}>
      {preview.active && preview.expiresAt ? (
        <Notice tone="info">
          {copy.active(formatDate(preview.expiresAt))}
        </Notice>
      ) : null}

      <div className="rs-legend-usage rs-flags-table">
        <table className="rs-legend-table">
          <thead>
            <tr>
              <th>{copy.columns.flag}</th>
              <th>{copy.columns.now}</th>
              <th>{copy.columns.preview}</th>
            </tr>
          </thead>
          <tbody>
            {featureFlagKeys.map((key) => (
              <tr key={key}>
                <th scope="row">
                  <code>{key}</code>
                </th>
                <td>
                  {enabled ? (
                    <Badge
                      tone={isFeatureOn(enabled, key) ? "accent" : "neutral"}
                    >
                      {isFeatureOn(enabled, key)
                        ? copy.choices.on
                        : copy.choices.off}
                    </Badge>
                  ) : (
                    copy.unknown
                  )}
                </td>
                <td>
                  <SegmentedControl
                    aria-label={copy.choose(key)}
                    options={choiceOptions}
                    value={choiceIn(overrides, key)}
                    onChange={(choice) => choose(key, choice)}
                  />
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      <Field
        label={copy.device.label}
        hint={copy.device.hint}
        className="rs-flags-device"
      >
        <Input
          value={device}
          maxLength={maxPreviewDeviceLength}
          placeholder={copy.device.placeholder}
          onChange={(event) => setDevice(event.target.value)}
        />
      </Field>

      <div className="rs-meta">
        <Button variant="primary" type="submit" disabled={!changed || busy}>
          {save.isPending ? copy.applying : copy.apply}
        </Button>
        <Button
          type="button"
          disabled={!preview.active || busy}
          onClick={() => {
            save.reset();
            clear.mutate();
          }}
        >
          {copy.clear}
        </Button>
        {error ? (
          <span className="rs-legend-error">{error.message}</span>
        ) : null}
      </div>
    </form>
  );
}
