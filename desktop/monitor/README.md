# Reelshelf Monitor

A macOS Rune app for Reelshelf operations: Overview, Storage, Transcoding, AI pipelines, Costs, Admin (accounts & reports), Grafana Dashboards, and GitHub Releases.

## Running locally

```sh
cd desktop
cargo run -p reelshelf-monitor
```

- Release builds target `https://reelshelf.app`; debug builds check `REELSHELF_API_BASE_URL` first.
- Useful debug env vars: `REELSHELF_MONITOR_SIGN_IN=1`, `REELSHELF_MONITOR_SEARCH=<query>`, `REELSHELF_MONITOR_SECTION=<section>`, and `REELSHELF_MONITOR_FIXTURES=1` (`REELSHELF_MONITOR_SCENE=<name>`).
- Grafana (tailnet-only) and GitHub (fine-grained read-only token: Contents, Pull requests, Actions on `PlusCosmic/reelshelf` and `PlusCosmic/infrastructure`) credentials are entered in Settings and stored in the login Keychain (`GRAFANA_URL`/`GRAFANA_TOKEN` and `GITHUB_TOKEN` override in debug builds).
- Render a live Grafana dashboard headless:

```sh
GRAFANA_URL=… GRAFANA_TOKEN=… cargo run -p reelshelf-monitor --example snap -- reelshelf-api 24h Latency 300 \
  -- --snap api-dark.png --theme dark --at 0.5
```

## Packaging & releases

Published to GitHub Releases as `reelshelf-monitor-<version>-macos-universal.dmg` (macOS 13+, tagged `monitor-v<major>.<minor>.<patch>` via `.github/workflows/publish-monitor.yml`, where patch counts commits touching `desktop/` or the workflow).

Build locally for the host architecture from `desktop/`:

```sh
version=$(monitor/packaging/version.sh)
REELSHELF_APP_VERSION=$version cargo build --release -p reelshelf-monitor
monitor/packaging/package.sh "$version" target/macos target/release/reelshelf-monitor
```

- **Signing secrets** (`MACOS_CERTIFICATE_P12`, `MACOS_CERTIFICATE_PASSWORD`, `MACOS_NOTARY_KEY`, `MACOS_NOTARY_KEY_ID`, `MACOS_NOTARY_ISSUER_ID`): used for Developer ID signing, notarization, and stapling. Without them, builds are ad-hoc signed; clear quarantine on downloaded ad-hoc builds with:

```sh
xattr -dr com.apple.quarantine "/Applications/Reelshelf Monitor.app"
```

- `packaging/icon.png` is rendered at 1024×1024 from `packaging/icon.svg`; re-render after editing the SVG.
- `CFBundleIdentifier` (`app.reelshelf.monitor`, enforced by `tests/packaging.rs`) is the macOS Keychain service key and must not change.
