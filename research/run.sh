#!/bin/bash
# Batch runner for the research prototype. Reads lines "outname recipe [--set key=value ...]" from stdin; at most 3 runs at a time, one core each.
# Build once first:  dotnet build prototype -c Release -o work/bin      Results: work/out/<outname>/
cd "$(dirname "$0")" || exit 1
export S="${CHEMLAB_WORK:-work}" CHEMLAB_PRIO=normal
grep -v '^$' | xargs -P 3 -L 1 bash -c 'o=$0; r=$1; shift; printf "=== %s\n%s\n" "$o" "$("$S/bin/chemlab.exe" run recipes/$r.json --out "$S/out/$o" --max-seconds 55 "$@" 2>&1)"'
