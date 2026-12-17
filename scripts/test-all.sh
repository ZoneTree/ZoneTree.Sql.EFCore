#!/usr/bin/env bash
# Run each transport/query combination separately to bound local CPU and memory use.
set -euo pipefail
cd "$(dirname "$0")/.."
export DOTNET_PROCESSOR_COUNT="${DOTNET_PROCESSOR_COUNT:-4}"
if [[ $# == 0 ]]; then set -- 10 11; fi
for major in "$@"; do
  [[ "$major" == 10 || "$major" == 11 ]] || { echo "Expected EF Core major 10 or 11" >&2; exit 2; }
  export EFCoreMajor="$major"
  results="${RUNNER_TEMP:-$PWD/artifacts}/specifications-$major"
  dotnet build -c Release
  options=(-c Release --no-build --blame-hang --blame-hang-timeout 10m)
  dotnet test tests/ZoneTree.Sql.EFCore.Tests "${options[@]}"
  for server in 0 1; do
    for native in 1 0; do
      echo "EF $major, server=$server, native=$native"
      ZONETREE_SPEC_SERVER=$server ZONETREE_SPEC_NATIVE=$native \
        dotnet test tests/ZoneTree.Sql.EFCore.Specifications -p:FullTests=true "${options[@]}" \
        --results-directory "$results" --logger "trx;LogFileName=$server-$native.trx"
    done
  done
  python3 scripts/compare-specifications.py "$results"/{0,1}-{0,1}.trx
done
