# Reelshelf for iPhone

The iOS app (`App/`), its Share Extension (`ShareExtension/`), and the code they share.

| Path                      | What                                                                                                                                                                                                                           |
| ------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `Packages/ReelshelfAPI`   | Swift OpenAPI Generator client (`Sources/ReelshelfAPI/Generated`, never hand-edited) and the middleware every request goes through (`X-Reelshelf-Client`, the app session's bearer token, 426 handling).                       |
| `Packages/ReelshelfCore`  | Everything that isn't a view: colour schemes, book cloths, gaming nights, PKCE and Sign in with Apple's nonce, AV1/HLS source choice, plan budgeting and trimming, and the background upload queue. Builds and tests on macOS. |
| `Shared/`                 | SwiftUI both targets compile: theme, components, upload sheet, trimmer, game search, and every string (`Strings.swift` → `Localizable.xcstrings`).                                                                             |
| `App/`, `ShareExtension/` | The two targets.                                                                                                                                                                                                               |
| `project.yml`             | XcodeGen spec for the committed `Reelshelf.xcodeproj`.                                                                                                                                                                         |

## Checks

```sh
./scripts/check.sh
```

runs everything: the generated files are up to date, both packages' tests, and the app's tests on a simulator. Run
it before pushing. CI (`.github/workflows/mobile-ios.yml`) does the same on `main`; on a pull request it builds
both targets and the tests but leaves the simulator run out, which takes a hosted runner about ten minutes.

## Sample data

A debug build launched with `-fixtures` starts signed in and shows sample data instead of calling the API; see
[`mobile/fixtures`](../fixtures/README.md).

## Generated files

CI regenerates these and fails on any difference:

- API client: `scripts/generate-api-client.sh` (from `frontend/src/api-client/Reelshelf.json`, generator pinned in
  `Tools/OpenAPIGenerator`). Run it after `bun run generate:api-client`; add an operation the app needs to
  `Packages/ReelshelfAPI/openapi-generator-config.yaml`.
- Strings catalog: `python3 scripts/generate-strings-catalog.py` after changing `Shared/Strings.swift`.
- Xcode project: `xcodegen generate` after changing `project.yml` or adding files.

## Uploads

The app and the Share Extension queue clips as JSON jobs in the App Group container (`group.app.reelshelf.ios`), each
moved through `UploadMachine` (hash, prepare, presign, send parts, complete) by `UploadEngine`. Parts are written to
their own files and sent by a background `URLSession` (`app.reelshelf.ios.uploads`, and
`app.reelshelf.ios.uploads.share` for the extension), so uploads finish after either process is gone; iOS wakes the
app to complete them. A passthrough trim the extension makes that comes out more than a second over the plan's limit
is left as `needsReencode` for the app to re-encode on its next launch.

## TestFlight and releases

`.github/workflows/publish-ios.yml` archives, signs and uploads Reelshelf (including the Share Extension) to TestFlight
on manual dispatch (`workflow_dispatch`) or when an `ios-v*` tag is pushed.

Required GitHub Actions secrets:

- `APPLE_TEAM_ID`: 10-character Apple Developer Team ID.
- `APP_STORE_CONNECT_ISSUER_ID`: App Store Connect API Issuer ID.
- `APP_STORE_CONNECT_KEY_ID`: App Store Connect API Key ID (Admin role).
- `APP_STORE_CONNECT_PRIVATE_KEY`: `.p8` private key contents.

Optional (reuses a single Apple Distribution certificate across CI runs instead of relying solely on cloud signing):

- `IOS_DISTRIBUTION_CERTIFICATE_P12`: base64-encoded Apple Distribution `.p12`.
- `IOS_DISTRIBUTION_CERTIFICATE_PASSWORD`: password for the `.p12`.
