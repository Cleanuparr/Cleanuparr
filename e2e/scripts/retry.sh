#!/usr/bin/env bash
#
# Runs a command up to five times, with a growing pause after each failure.
#
# For image pulls: GitHub's registry refuses some of them when many jobs pull at once.
#
set -uo pipefail

TRIES=5
PAUSE="${RETRY_PAUSE:-10}"

for ((try = 1; try <= TRIES; try++)); do
  "$@" && exit 0
  code=$?
  if ((try < TRIES)); then
    echo "Try $try of $TRIES failed, next one in $((PAUSE * try))s: $*" >&2
    sleep $((PAUSE * try))
  fi
done

exit "$code"
