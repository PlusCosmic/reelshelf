#!/usr/bin/env bash
# Regenerates the iOS app's API client (mobile/ios/Packages/ReelshelfAPI/Sources/ReelshelfAPI/Generated) from the
# OpenAPI document the frontend's client is generated from, with the generator version pinned in
# mobile/ios/Tools/OpenAPIGenerator/Package.swift. CI runs this and fails when it changes anything.
set -euo pipefail

ios_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
repo_root="$(cd "$ios_dir/../.." && pwd)"
spec="$repo_root/frontend/src/api-client/Reelshelf.json"
package="$ios_dir/Packages/ReelshelfAPI"
output="$package/Sources/ReelshelfAPI/Generated"
tool="$ios_dir/Tools/OpenAPIGenerator"

# SWIFT_OPENAPI_GENERATOR names a generator already built from Tools/OpenAPIGenerator (CI keeps one); otherwise build it.
generator="${SWIFT_OPENAPI_GENERATOR:-}"
if [ ! -x "$generator" ]; then
  swift build --package-path "$tool" -c release --product swift-openapi-generator >&2
  generator="$(swift build --package-path "$tool" -c release --show-bin-path)/swift-openapi-generator"
fi

prepared="$(mktemp -d)/Reelshelf.json"
python3 "$ios_dir/scripts/prepare-openapi.py" "$spec" "$prepared"

rm -rf "$output"
mkdir -p "$output"
"$generator" generate \
  --config "$package/openapi-generator-config.yaml" \
  --output-directory "$output" \
  "$prepared" >&2
echo "Generated $(ls "$output" | tr '\n' ' ')into ${output#"$repo_root"/}"
