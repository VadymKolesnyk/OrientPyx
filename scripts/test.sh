#!/usr/bin/env bash
# Runs the OrientPyx tests through scripts/test.cs, a .NET file-based app (needs only the .NET 10 SDK), the same on
# Windows (Git Bash, the assistant's shell) and macOS / Linux (bash, zsh). Options are documented in test.cs:
#   scripts/test.sh <name>... | --full | --build   [--no-build]
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
# Run a copy named by the file's content: `dotnet run` rebuilds a changed file in place, which fails while another
# session's run still holds the old build — each version gets its own folder (and build cache) instead.
dir="${TMPDIR:-/tmp}/orientpyx-test-runner/$(cksum < scripts/test.cs | tr -s ' ' '-')"
if [ ! -f "$dir/test.cs" ]; then
  mkdir -p "$dir"
  cp scripts/test.cs "$dir/test.cs.$$"
  mv -f "$dir/test.cs.$$" "$dir/test.cs"
fi
exec dotnet run --file "$dir/test.cs" -- "$@"
