#!/usr/bin/env bash
#
# Prints the e2e suite matrix as JSON for the CI workflow to consume.
#
# A workflow triggered by an issue comment runs the default branch's copy, so a
# matrix written inline in e2e.yml can only change by merging. Here it is a
# checked-out file, and a PR can add or retime a leg.
#
# stack-target raises everything except the app, so a leg can do that while the
# app image is still building. image-variant picks which image it then runs.
#
# budget-minutes caps the test step. A leg past 80% of it warns, so split it then.
#
# shards turns one suite into that many legs, each running part of its specs.
#
# shard-weights holds the number of tests per shard. Without it, every shard gets the same number.
# Take the numbers from the test timings, so that every shard runs for about the same time.
#
set -euo pipefail

suites=()

# These folders need only the app, Keycloak, nginx and the wiremocks.
suites+=('{
  "name": "core-1",
  "budget-minutes": 15,
  "stack-target": "up-stack-core",
  "image-variant": "plain",
  "projects": "--project=api-key-env --project=arr --project=blacklist-sync --project=core --project=general"
}')

suites+=('{
  "name": "core-2",
  "budget-minutes": 15,
  "stack-target": "up-stack-core",
  "image-variant": "plain",
  "projects": "--project=account --project=auth --project=notifications --project=oidc --project=regression --project=seeker --project=signalr"
}')

# Same stack, but the app is built from patched sources so the Seeker can be
# triggered instead of waited for. See e2e/patches.
suites+=('{
  "name": "seeker-fast",
  "budget-minutes": 10,
  "stack-target": "up-stack-core",
  "image-variant": "patched",
  "projects": "--project=seeker-fast"
}')

# These folders need the torrent clients and the tracker.
# Each gets its own leg, since together they made the slowest leg.
suites+=('{
  "name": "download-cleaner",
  "budget-minutes": 15,
  "shards": 3,
  "shard-weights": [33, 94, 79],
  "stack-target": "up-stack-clients",
  "image-variant": "plain",
  "projects": "--project=download-cleaner"
}')

suites+=('{
  "name": "download-client",
  "budget-minutes": 20,
  "stack-target": "up-stack-clients",
  "image-variant": "plain",
  "projects": "--project=download-client"
}')

suites+=('{
  "name": "queue-cleaner",
  "budget-minutes": 20,
  "stack-target": "up-stack-clients",
  "image-variant": "plain",
  "projects": "--project=queue-cleaner"
}')

suites+=('{
  "name": "malware-blocker",
  "budget-minutes": 15,
  "stack-target": "up-stack-clients",
  "image-variant": "plain",
  "projects": "--project=malware-blocker"
}')

# This folder needs the real arrs, the fake indexer and qBittorrent.
suites+=('{
  "name": "live-arr",
  "budget-minutes": 20,
  "stack-target": "up-stack-arr",
  "image-variant": "plain",
  "projects": "--project=live-arr"
}')

# Same stack as live-arr, patched like seeker-fast.
suites+=('{
  "name": "live-arr-fast",
  "budget-minutes": 20,
  "shards": 2,
  "stack-target": "up-stack-arr",
  "image-variant": "patched",
  "projects": "--project=live-arr-fast"
}')

# This folder needs the real LazyLibrarian, the fake indexer and qBittorrent.
suites+=('{
  "name": "live-lazylibrarian",
  "budget-minutes": 15,
  "stack-target": "up-stack-lazylibrarian",
  "image-variant": "plain",
  "projects": "--project=live-lazylibrarian"
}')

matrix=$(printf '[%s]' "$(IFS=,; printf '%s' "${suites[*]}")")

# A folder in no leg never runs in CI.
folders=$(sed -n '/^const FOLDERS = \[/,/^\] as const;/p' "$(dirname "${BASH_SOURCE[0]}")/../playwright.config.ts" \
  | sed -n "s/^ *'\([^']*\)',$/\1/p" | sort)
projects=$(jq -r '.[].projects' <<<"$matrix" | tr ' ' '\n' | sed -n 's/^--project=//p' | sort)

problems=$(
  comm -23 <(echo "$folders") <(uniq <<<"$projects") | sed 's/^/in no leg: /'
  comm -13 <(echo "$folders") <(uniq <<<"$projects") | sed 's/^/not a folder: /'
  uniq -d <<<"$projects" | sed 's/^/in more than one leg: /'
)
if [ -n "$problems" ]; then
  sed 's/^/ci-matrix: /' <<<"$problems" >&2
  exit 1
fi

matrix=$(jq '[.[] | (.shards // 1) as $total
  | (.["shard-weights"] // []) as $weights
  | if ($weights | length) > 0 and ($weights | length) != $total then
      error("\(.name) needs one shard weight per shard")
    else . end
  | .["shard-weights"] = ($weights | map(tostring) | join(":"))
  | if $total == 1 then .
    else range(1; $total + 1) as $shard
      | .name += "-\($shard)" | .projects += " --shard=\($shard)/\($total)"
    end
  | del(.shards)]' <<<"$matrix")

# jq compacts it to the single line an Actions output needs, and rejects a malformed entry.
jq -c <<<"$matrix" '
  if all(.[]; .["budget-minutes"] | type == "number") then . else error("every leg needs a numeric budget-minutes") end
'
