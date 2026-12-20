#!/usr/bin/env bash
# Decides which CI jobs a change can affect. Reads the changed paths on stdin, one a line, and prints
# `frontend=`, `api=`, `api_client=` and `desktop=` (true or false) for $GITHUB_OUTPUT.
#
# A path adds the jobs of every rule it matches. A path no rule knows runs everything, so a new top-level folder
# is tested in full until it is given a rule here. The rules follow what each job reads, not only where its code
# lives: the API's tests read frontend sources and the desktop app's links, and the desktop tests read the
# frontend's styles, API document and installed packages.
set -euo pipefail

frontend=false api=false api_client=false desktop=false

all() { frontend=true api=true api_client=true desktop=true; }

while IFS= read -r path; do
  [ -n "$path" ] || continue
  known=false

  # Prettier checks every Markdown file in the repository (`bun run check`).
  case "$path" in
    *.md) frontend=true known=true ;;
  esac

  case "$path" in
    .github/workflows/ci.yml | .github/scripts/*)
      all; known=true ;;
    frontend/*)
      all; known=true ;;
    package.json | bun.lock | bunfig.toml | .prettierignore)
      frontend=true api_client=true desktop=true known=true ;;
    api/* | tests/* | workers/* | tools/* | migrations/* | Reelshelf.sln | Dockerfile | .dockerignore)
      api=true api_client=true known=true ;;
    desktop/app/src/links.rs)
      desktop=true api=true known=true ;;
    desktop/*)
      desktop=true known=true ;;
    mobile/* | docs/* | .windlass/* | .github/workflows/* | .gitignore | reelshelf-logo.svg)
      known=true ;;
  esac

  if [ "$known" = false ]; then all; fi
done

printf 'frontend=%s\napi=%s\napi_client=%s\ndesktop=%s\n' "$frontend" "$api" "$api_client" "$desktop"
