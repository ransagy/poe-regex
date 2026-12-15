#!/bin/sh
# Run the PoE2/PoE1 data-build tool in Release configuration.
# Heavy matrix commands reject Debug builds because they are dramatically
# slower; this wrapper keeps every data refresh on the release path.
set -eu

root=$(CDPATH= cd "$(dirname "$0")/.." && pwd)
cd "$root"
exec "${DOTNET:-dotnet}" run --project tools/PoeRegex.Data.Build --configuration Release -- "$@"
