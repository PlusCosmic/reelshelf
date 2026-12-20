#!/usr/bin/env bash
# Everything CI checks for the iOS app, plus the app's tests on a simulator, which CI runs only on main (a hosted
# runner takes about ten minutes to boot a simulator and launch the test host; a Mac with Xcode takes seconds).
# Run it before pushing a change under mobile/ios. Needs Xcode, XcodeGen and `bun install` at the repository root.
set -euo pipefail

ios_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ios_dir"

step() { printf '\n== %s\n' "$1"; }

# Generated files: regenerating must change nothing.
state() { git status --porcelain -- . | shasum; git diff -- . | shasum; }
before="$(state)"
step "API client"
./scripts/generate-api-client.sh 2>/dev/null
step "Strings catalog"
python3 scripts/generate-strings-catalog.py
step "Xcode project"
xcodegen generate --spec project.yml --quiet
if [ "$(state)" != "$before" ]; then
  git status --short -- .
  echo "Generated files were out of date and have been regenerated; commit them." >&2
  exit 1
fi

package_tests() {
  local out status=0
  out="$(swift test --package-path "Packages/$1" 2>&1)" || status=$?
  grep -E "error:|✘|Test run" <<<"$out" || true
  if [ "$status" -ne 0 ]; then tail -n 40 <<<"$out"; exit "$status"; fi
}
step "ReelshelfAPI tests"
package_tests ReelshelfAPI
step "ReelshelfCore tests"
package_tests ReelshelfCore

step "App build and tests on a simulator"
udid="$(xcrun simctl list devices available -j | python3 -c '
import json, sys
devices = json.load(sys.stdin)["devices"]
booted = [d["udid"] for r in devices if "iOS" in r for d in devices[r] if d["name"].startswith("iPhone") and d["state"] == "Booted"]
anyone = [d["udid"] for r in sorted(devices, reverse=True) if "iOS" in r for d in devices[r] if d["name"].startswith("iPhone")]
print((booted or anyone or [""])[0])
')"
[ -n "$udid" ] || { echo "No iPhone simulator is available" >&2; exit 1; }
log="$(mktemp -t reelshelf-xcodebuild)"
status=0
xcodebuild test \
  -project Reelshelf.xcodeproj \
  -scheme Reelshelf \
  -destination "id=$udid" \
  -derivedDataPath "${TMPDIR:-/tmp}/reelshelf-ios-check" \
  -skipPackagePluginValidation \
  CODE_SIGNING_ALLOWED=NO \
  > "$log" 2>&1 || status=$?
grep -E "error:|✘|Test run|\*\* (BUILD|TEST)" "$log" || true
if [ "$status" -ne 0 ]; then tail -n 60 "$log"; echo "Full log: $log" >&2; fi
exit "$status"
