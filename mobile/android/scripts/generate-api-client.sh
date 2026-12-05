#!/usr/bin/env bash
# Regenerates the Kotlin API client in mobile/android/api-client from the API's OpenAPI document
# (frontend/src/api-client/Reelshelf.json), with the same openapi-generator version as the web client
# (frontend/openapitools.json). CI runs this and fails on any diff, so commit what it writes.
#
# Needs Java and the repository's dependencies (`bun install --frozen-lockfile` at the root).
set -euo pipefail

android_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
repo_root="$(cd "$android_dir/../.." && pwd)"
spec="$repo_root/frontend/src/api-client/Reelshelf.json"
out="$android_dir/api-client"
generator="$repo_root/frontend/node_modules/.bin/openapi-generator-cli"

if [[ ! -x "$generator" ]]; then
  echo "openapi-generator-cli isn't installed. Run 'bun install --frozen-lockfile' at the repository root." >&2
  exit 1
fi

# Only generated files go; build.gradle.kts and .openapi-generator-ignore are ours.
rm -rf "$out/src/main" "$out/.openapi-generator"

# The generator reads its version from openapitools.json in the working directory.
cd "$repo_root/frontend"
"$generator" generate \
  --input-spec "$spec" \
  --generator-name kotlin \
  --output "$out" \
  --ignore-file-override "$out/.openapi-generator-ignore" \
  --global-property apiDocs=false,modelDocs=false,apiTests=false,modelTests=false \
  --type-mappings AnyType=JsonElement \
  --import-mappings JsonElement=kotlinx.serialization.json.JsonElement \
  --additional-properties library=jvm-okhttp4,serializationLibrary=kotlinx_serialization,packageName=app.reelshelf.api,dateLibrary=java8,enumUnknownDefaultCase=true,omitGradleWrapper=true,omitGradlePluginVersions=true,sourceFolder=src/main/kotlin \
  > /dev/null
