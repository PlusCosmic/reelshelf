# Sample data for the apps

Debug builds of the iOS and Android apps can start signed in and answer every API call from this folder instead of
the network, so every screen can be opened with no account and no connection. Release builds contain neither the
data nor the code that reads it.

- `api.json`: the routes. Each has a `method`, a `path` (`*` stands for any one segment), optional `query` values
  that must match, a `status` and a `body`. The first route that matches answers; anything else is a 404. Writes
  (rename, move to bin, restore) are acknowledged but change nothing.
- `media/`: the files `fixture-media://name` in a body points at (covers, thumbnails and one short H.264 clip, all
  generated).

Each platform has a test that calls every route through its generated client (`FixtureTransportTests` on iOS,
`FixtureInterceptorTest` on Android), so a change to the API's contract that the sample data no longer fits fails
CI.

## Running with it

iOS, on a simulator:

```sh
xcrun simctl launch booted app.reelshelf.ios -fixtures
# With a book already pulled out, by its slug:
xcrun simctl launch booted app.reelshelf.ios -fixtures -fixtureBook apex-legends
```

Android, on an emulator or phone (it stays on until started with `false`):

```sh
adb shell am start -n app.reelshelf.android/.MainActivity --ez fixtures true
```

## Your own data

A folder `mobile/fixtures.local/` with the same layout (or a link of that name to one kept elsewhere) is never
committed. Android debug builds use it in place of
this folder when it exists. On iOS, pass its path after the flag (the simulator reads it straight from the Mac):

```sh
xcrun simctl launch booted app.reelshelf.ios -fixtures "$PWD/mobile/fixtures.local"
```
