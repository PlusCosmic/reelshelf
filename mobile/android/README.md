# Reelshelf for Android

The Android app (issue #397): sign in with Discord, Twitch, Google or Apple, browse the shelf, play clips, and add clips from the phone or any app's share sheet. Uploads run in the background and pick up where they stopped.

## Modules

- `api-client/`: Kotlin client generated from the API's OpenAPI document (`frontend/src/api-client/Reelshelf.json`) with OkHttp and kotlinx.serialization. Never edit `src/main` by hand; run `scripts/generate-api-client.sh` (needs `bun install --frozen-lockfile` at the repository root) and commit what it writes. CI fails on any difference.
- `core/`: plain Kotlin/JVM, no Android. PKCE and the app sign-in callback, book cloths and gaming nights (ports of the website's `bookStyle.ts` and `gamingSession.ts`), plan and trim budgeting, the upload queue and multipart upload protocol, AV1 playback decisions and fallback reports, and the session interceptor (`X-Reelshelf-Client: android/<version>`, 401 and 426 handling).
- `app/`: the Compose app. Material 3 themed with the website's five colour schemes, Media3 for playback and trimming, WorkManager for uploads, and the Android Keystore for the session token.

## How it works

- **Sign-in**: a Custom Tab opens `/auth/{provider}/login?client=android&code_challenge=…`; the verified App Link `https://reelshelf.app/auth/app/callback` brings back a one-time code, which `POST /api/app/sessions` trades, with the PKCE verifier, for an app session. The `rsa_…` token is sealed with AES-256-GCM under a Keystore key. Linking another sign-in from Settings uses the same flow with `intent=link` and `POST /api/app/links`.
- **Playback**: the AV1 MP4 plays when a decoder (hardware or software) takes the clip's size and frame rate; otherwise the H.264 stream plays and `POST /api/playback/fallback` records why. If AV1 drops too many frames, the player switches to the stream at the same moment and reports `fell_behind`.
- **Uploads**: picked or shared videos are copied into private storage straight away. Clips longer than the plan allows open the trimmer, which cuts without re-encoding first and re-encodes to H.264 only when keyframes leave the cut more than a second too long. The queue is a JSON file written atomically; a `dataSync` foreground worker uploads one clip at a time, part by part, resuming from the parts storage already holds.

## Commands

Run from `mobile/android` with JDK 21 and the Android SDK (`ANDROID_HOME` or `local.properties`):

```sh
./gradlew :core:test :app:testDebugUnitTest :app:lintDebug :app:assembleDebug
./scripts/generate-api-client.sh
```

`ThemeTokensTest` reads `@pluscosmic/ui`'s tokens from `frontend/node_modules`, so run `bun install --frozen-lockfile` at the repository root first.

## Sample data

A debug build started with `--ez fixtures true` signs in as a sample account and shows sample data instead of calling the API; see [`mobile/fixtures`](../fixtures/README.md).
