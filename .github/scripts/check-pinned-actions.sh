#!/usr/bin/env bash
# Lists third-party actions used without a full commit hash and fails when there are any.
set -euo pipefail

dir="${1:-.github}"

if [[ ! -d "$dir" ]]; then
  echo "Directory not found: $dir" >&2
  exit 2
fi

unpinned=$(grep -rnE --include='*.yml' --include='*.yaml' "^[[:space:]]*(-[[:space:]]+)?[\"']?uses[\"']?[[:space:]]*:" "$dir" \
  | grep -vE "^[^:]+:[0-9]+:[[:space:]]*(-[[:space:]]+)?[\"']?uses[\"']?[[:space:]]*:[[:space:]]*[\"']?(\./|actions/|[^@[:space:]]+@[0-9a-f]{40}([\"'[:space:]]|$))" || true)

if [[ -n "$unpinned" ]]; then
  echo "Pin these actions to a full commit hash, with the version in a comment:"
  echo "$unpinned"
  exit 1
fi

echo "All third-party actions are pinned"
