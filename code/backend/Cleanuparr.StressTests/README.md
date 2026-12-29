# Cleanuparr.StressTests

A harness for measuring the real memory, CPU and database footprint of `Seeker`,
`CustomFormatScoreSyncer` and the job scenarios under large-library loads, against either the
production Docker image or a plain app process on the host.

The project is excluded from `dotnet test` discovery (`IsTestProject=false`, no test SDK).
Its unit tests live in `Cleanuparr.StressTests.Tests`.

## Modes

`Program.cs` dispatches on `--mode`:

- `--mode mock`: an env-driven Kestrel server that generates and streams fake Sonarr/Radarr JSON.
  This is what runs inside the `mock-arr` container.
- `--mode driver`: a host-side orchestrator. It seeds arr config into the running app through its
  REST API, triggers the target job, samples app memory and CPU through the selected target, reads
  the job run from the events database, and writes a report.
- `--mode seed`: fills the events database with deterministic sample data before the app starts.
  See [Seeding](#seeding).
- `--mode files`: creates the downloads and media folders for the disk-based scenarios. With the
  container target the driver starts it from the mock image with `docker run --volumes-from <app>`
  and root, then changes the created tree to `PUID:PGID` in one `chown` pass. With the process
  target the driver runs the layout directly under its temporary data folder.
- `--mode summary`: prints one table for a set of scenario reports.
- `--mode compare`: writes a Markdown comparison table for several report roots. See
  [Comparing reports](#comparing-reports).

## Topology

`docker-compose.stress.yml` defines these containers:

- `mock-arr` (image `cleanuparr-stress-mock`): serves generated Sonarr and Radarr library data,
  wanted lists, queue, history, commands and score endpoints, plus a mock download client on the
  same port selected by `STRESS_CLIENT`: `qbittorrent` (default), `transmission`, `deluge`,
  `utorrent`, `rtorrent`, `sabnzbd` or `amule`. Library and queue sizes come from `STRESS_LIBRARY`
  or the individual `STRESS_ITEMS_*` variables. Every mock serves the same `STRESS_ITEMS_TORRENTS`
  downloads derived from the mock arr queue in the same order, so their ids equal the queue
  download ids in that client's id format: 40 hex characters for torrent clients, `SABnzbd_nzo_...`
  for SABnzbd and a 32 character MD4 form for aMule. Each download has
  `STRESS_ITEMS_TORRENT_FILES` files and a deterministic share of them
  (`STRESS_BLOCKED_FILE_SHARE`) carries the blocked-file token. All client requests the app sends
  are served (login/version, whole list, single lookup, properties, files, trackers, labels and
  every change), including `ids`, `hashes`, `nzo_ids` filters and the qBittorrent category
  changes. Replies follow the real client's shape, field order and number types, and the large list
  and file replies are built once and reused. Commands are acknowledged without mutating the list,
  so a deleted item stays in the list and repeated runs do the same work. `STRESS_MUTATE_MOCK=1`
  enables mutation for the scheduled `long-run` scenario: deletes and category changes update the
  mock state so repeated runs do not keep striking and deleting the same static data.
  `STRESS_ARR_INSTANCES` and `STRESS_CLIENT_INSTANCES` start additional mock servers in the same
  process on consecutive ports (`base + i` for arr instances, `base + 100 + j` for client
  instances). Queue records are divided across arr instances and downloads across client
  instances without changing the totals. `/stress/category-changes` returns every recorded
  qBittorrent category change, and `/stress/blocklist-patterns?patterns=N` serves the generated
  blocklist.
- `app` (image `cleanuparr-stress-app`): the production image, normally built from a throwaway git
  worktree with `stress-fast.patch` applied (see below). `/config` and `/data` are named volumes;
  `/data` is shared with the file helper and holds the downloads, media and orphaned folders.
- `postgres` (image `postgres:17-alpine`, profile `postgres`): optional database backend.
- `seeder` (profile `seed`): runs `--mode seed` inside the mock image against the config volume or
  the Postgres service.

The driver runs on the host. It talks to `app` over its published REST port, to Docker for cgroup
reads (`docker exec cat`) and database copy fallbacks, and reads Postgres directly when
`STRESS_DB=postgres`.

### Process target

`STRESS_TARGET=process` runs without Docker. The driver starts the harness itself with
`--mode mock` as a child process, starts `STRESS_APP_BINARY` with a new empty config folder in a
temporary directory (`CLEANUPARR_CONFIG_PATH`, `PORT` from `STRESS_APP_PORT`), waits for health,
runs the scenario, stops both processes with SIGTERM and removes the temporary directory. The
driver only signals the process ids it started. `CLEANUPARR_CONFIG_PATH` and `CLEANUPARR_LOGS_PATH`
stay inside that temporary directory. `make stress-process` passes `STRESS_CONFIG_DIR` pointing at a
temporary folder it created and removed itself; the driver does not delete a supplied directory.
The app process uses the same polling file watcher setting as the app image.

The Seeker scenarios (`seeker-sonarr`, `seeker-radarr`) and `all-features` with Seeker need a binary built
with `stress-fast.patch` applied, because the stock app rejects a manual `Seeker` trigger and
adds a random pre-search delay. Build a patched binary from a throwaway worktree:

```sh
git worktree add --detach /tmp/cleanuparr-stress-wt HEAD
git -C /tmp/cleanuparr-stress-wt apply "$PWD/code/backend/Cleanuparr.StressTests/stress-fast.patch"
dotnet publish /tmp/cleanuparr-stress-wt/code/backend/Cleanuparr.Api/Cleanuparr.Api.csproj \
  -c Release -o /tmp/cleanuparr-stress-app
STRESS_TARGET=process STRESS_APP_BINARY=/tmp/cleanuparr-stress-app/Cleanuparr \
  make stress-process STRESS_SCENARIO=seeker-sonarr
```

The default target is `container`. Scenarios never branch on the target; start, stop, restart,
memory, CPU time, database size, SQLite reads, file helper and file counting live behind one
target interface.

Process memory is read from `/proc/<pid>/status` `VmRSS` with `VmHWM` as peak on Linux, and from
`ps -o rss=,cputime= -p <pid>` with the highest sample as peak on macOS. CPU time comes from
`/proc/<pid>/stat` or `ps`. The report records which measurement produced the numbers, because
process RSS and container cgroup `memory.current` are not the same measure.

SQLite scenarios work with the process target against the temporary config folder. Postgres works
when a server is reachable with the `POSTGRES_*` settings. `orphaned-files`, `hardlinks`,
`all-features`, `download-cleaner`, `idle`, `long-run`, `api-pages`, `event-cleanup`, `startup`
and the job scenarios use a temporary data folder for downloads and media. A scenario the client
cannot run is still skipped with a printed reason and `skipReason` in `summary.json`; a skip is not
a pass.

## Building and running

All commands run from the `code` directory. `make stress` chains `stress-build-mock`,
`stress-build-app`, `stress-seed`, `stress-up`, `stress-run`, `stress-down`. Each target is also
standalone.

| Target | Does |
| --- | --- |
| `stress-build-mock` | Builds the `cleanuparr-stress-mock` image. |
| `stress-build-app` | Creates a throwaway worktree at `HEAD`, applies `stress-fast.patch`, builds the app image from it. |
| `stress-seed` | Runs the seeder against the `config` volume or Postgres service before the app starts. |
| `stress-up` | Starts the containers via `docker-compose.stress.yml`. |
| `stress-run` | Runs the driver (`--mode driver`) against the running containers. |
| `stress-down` | Tears down containers and the named volumes, removes the worktree. |
| `stress-all` | Builds both images once, then runs every scenario in `STRESS_ALL_SCENARIOS` (`seeker-sonarr`, `seeker-radarr`, `cfsync-sonarr`, `cfsync-radarr`, `queue-cleaner`, `malware-blocker`, `download-cleaner`, `api-pages`, `event-cleanup`, `startup`, `idle`) against the same `STRESS_DB` with fresh volumes per scenario. Prints one summary table and exits non-zero when any scenario fails. |
| `stress-process` | Runs one scenario against `STRESS_APP_BINARY` with `STRESS_TARGET=process`. Seeds through `--mode seed` as a process into a temporary config folder shared with the driver, starts the mock and app as processes, and cleans up the temporary folder. No Docker needed. Same settings as `stress`. |

### Configuration

| Variable | Default | Purpose |
| --- | --- | --- |
| `STRESS_TARGET` | `container` | `container` or `process`. |
| `STRESS_APP_BINARY` | unset | Path to the app executable for the process target. Required when `STRESS_TARGET=process`. |
| `STRESS_CONFIG_DIR` | unset | Existing config directory for the process target, used by `make stress-process` to share the seeded database. Unset creates a fresh folder in the driver's temporary directory. |
| `STRESS_PROJECT_NAME` | `cleanuparr-stress` | Compose project and container/network/volume prefix. The defaults for images, worktree and output directory follow it, so two stacks with different names run side by side. |
| `STRESS_WORKTREE` | `/tmp/<project>-wt` | Throwaway worktree used by `stress-build-app`. |
| `STRESS_APP_REF` | `HEAD` | Git ref checked out into the throwaway worktree by `stress-build-app`; set a commit to build a baseline image for comparison. |
| `STRESS_APP_IMAGE` | `<project>-app` | App image tag; point at any image that serves the same API. |
| `STRESS_MOCK_IMAGE` | `<project>-mock` | Mock/seeder image tag. |
| `STRESS_APP_PORT` | `5000` | Host port for the app. With the process target this is the app's `PORT`. |
| `STRESS_MOCK_PORT` | `9100` | Host port for the mock admin endpoint; the mock listens on 9100 inside the container, and on this port in the process target. |
| `STRESS_MEM_LIMIT` | `512m` | App container memory limit. |
| `STRESS_CPU_LIMIT` | `1.0` | App container CPU limit. |
| `STRESS_DB` | `sqlite` | `sqlite` or `postgres`. Postgres enables the `postgres` compose profile. |
| `STRESS_POSTGRES_USER` / `PASS` / `DB` / `PORT` | `cleanuparr` / `cleanuparr` / `cleanuparr` / `55432` | Postgres credentials, database and host port. |
| `STRESS_PUID` / `STRESS_PGID` | `1000` / `1000` | File owner used for the config volume. |
| `STRESS_CLIENT` | `qbittorrent` | Mock download client: `qbittorrent`, `transmission`, `deluge`, `utorrent`, `rtorrent`, `sabnzbd` or `amule`. |
| `STRESS_LIBRARY` | unset | Size preset `small`, `medium` or `large` filling all sizes in the table below and the seeder preset. An explicit size on its own still wins. |
| `STRESS_ITEMS_SERIES` | `1000` | Generated Sonarr series count. `STRESS_SERIES` is accepted as an alias. |
| `STRESS_ITEMS_MOVIES` | `1000` | Generated Radarr movie count. `STRESS_MOVIES` is accepted as an alias. |
| `STRESS_ITEMS_EPISODES` | `20` | Generated episodes per series. `STRESS_EPISODES_PER_SERIES` is accepted as an alias. With `STRESS_LIBRARY` set, series count is derived so series times episodes per series gives the preset episode total. |
| `STRESS_ITEMS_QUEUE` | `100` | Generated queue records per arr. |
| `STRESS_ITEMS_TORRENTS` | `100` | Downloads served by the mock download client. |
| `STRESS_ITEMS_TORRENT_FILES` | `4` | Files per mock torrent. |
| `STRESS_BLOCKED_FILE_SHARE` | `0.25` | Share of mock torrent files matching the mock blocklist. |
| `STRESS_SEED` | `42` | Deterministic generator seed. |
| `STRESS_SCENARIO` | `cfsync-sonarr` | Scenario to run. |
| `STRESS_REPEAT` | `1` | Run the scenario N times and aggregate metrics. |
| `STRESS_PAGE_REQUESTS` | `50` | Requests per endpoint for `api-pages`. |
| `STRESS_ARR_INSTANCES` | `1` | Arr instances registered by the driver. |
| `STRESS_CLIENT_INSTANCES` | `1` | Download client instances registered by the driver. |
| `STRESS_BLOCKLIST_PATTERNS` | `5000` | Lines in the generated blocklist for `malware-blocker-patterns`. |
| `STRESS_DISK_ENTRIES` | `1.25 x STRESS_ITEMS_TORRENTS x STRESS_ITEMS_TORRENT_FILES` | Files in the downloads folder for `orphaned-files` and `hardlinks`. |
| `STRESS_LOG_LEVEL` | `Information` | Log level set through the general settings API before every scenario; written to `summary.json` as `logLevel`. |
| `STRESS_IDLE_SECONDS` | `120` | Sampling window of `idle`. |
| `STRESS_LONG_RUN_MINUTES` | `60` | Duration of `long-run`. |
| `STRESS_MUTATE_MOCK` | `1` for `long-run`, unset otherwise | Enables mock state mutation for scheduled repeats. |
| `STRESS_PAGE_CONCURRENCY` | `4` | Concurrent requests for `api-pages`. |
| `STRESS_EVENT_RETENTION_DAYS` | `7` | Event retention configured by `event-cleanup`. |
| `STRESS_OUTPUT` | `stress-reports/<project>/<scenario>` | Report output directory. |
| `STRESS_SEED_PRESET` | `small` (or `STRESS_LIBRARY`) | Seeder preset (`small`, `medium`, `large`). When unset, `STRESS_LIBRARY` selects the preset. |
| `STRESS_SEED_ARGS` | `--preset $(STRESS_SEED_PRESET)` | Extra arguments passed to `--mode seed`. |

Library presets set every size at once. A size set on its own (`STRESS_ITEMS_*`) wins over the
preset, and the defaults above apply when `STRESS_LIBRARY` is not set.

| Size | small | medium | large |
| --- | ---: | ---: | ---: |
| torrents | 100 | 1,000 | 10,000 |
| files per torrent (average) | 10 | 10 | 10 |
| movies | 500 | 2,000 | 10,000 |
| episodes in total | 2,500 | 20,000 | 100,000 |
| arr queue records | 10 | 50 | 500 |
| seeded events | 10,000 | 100,000 | 1,000,000 |

Series counts are chosen so series times episodes per series gives the episode total (20 episodes
per series by default: 125, 1,000 and 5,000 series). `STRESS_LIBRARY` also picks the matching
seeder preset, so the seeded events count follows the table; an explicit `STRESS_SEED_PRESET`,
`--preset` or `STRESS_ITEMS_EVENTS` still wins.

Postgres connection variables follow `docs/docs/installation/database.mdx`: `DATABASE_PROVIDER=postgres`
plus `POSTGRES_HOST`, `POSTGRES_PORT`, `POSTGRES_USER`, `POSTGRES_PASS`, `POSTGRES_DB`.
`STRESS_DB=postgres` selects the service in composes and passes these variables to both containers.

## Scenarios

| `STRESS_SCENARIO` | Arr type | Job / action |
| --- | --- | --- |
| `seeker-sonarr` | sonarr | `Seeker` |
| `seeker-radarr` | radarr | `Seeker` |
| `cfsync-sonarr` | sonarr | `CustomFormatScoreSyncer` |
| `cfsync-radarr` | radarr | `CustomFormatScoreSyncer` |
| `queue-cleaner` | sonarr | `QueueCleaner` |
| `malware-blocker` | sonarr | `MalwareBlocker` |
| `malware-blocker-patterns` | sonarr | `MalwareBlocker` with a generated `STRESS_BLOCKLIST_PATTERNS`-line blocklist |
| `download-cleaner` | none | `DownloadCleaner` |
| `orphaned-files` | none | `DownloadCleaner` with only orphaned files enabled |
| `hardlinks` | none | `DownloadCleaner` with only unlinked downloads enabled |
| `all-features` | sonarr | Queue Cleaner, Malware Blocker, Download Cleaner, Seeker and Custom Format Score Sync once each |
| `idle` | sonarr | nothing scheduled, sampled memory and CPU |
| `long-run` | sonarr | all jobs on their schedules plus API page calls every minute |
| `api-pages` | none | API page benchmark |
| `event-cleanup` | none | startup `EventCleanupService` run |
| `startup` | none | container start to healthy |

Each job scenario creates the download client selected by `STRESS_CLIENT` through the API.
Scenarios the selected client cannot do are skipped: the driver prints why, writes `skipReason`
in `summary.json`, and the summary table shows `SKIP`. A skipped scenario is not a failure and not
a pass. `queue-cleaner` creates a stall rule and a slow rule over the whole queue and runs the job
three times (the rule minimum), so only the stalled and slow torrents reach the strike limit; it
is skipped for SABnzbd, which has no per-item stall or slow rules. `malware-blocker` configures a
Sonarr blocklist served by the mock (`/stress/blocklist`), deletes on any blocked file and checks
the removal events; it is skipped for SABnzbd (the scan reads files on disk, the mock serves none)
and for aMule (one file name per download, not a file list). `download-cleaner` creates seeding
rules with category, tracker and tag filters over the completed torrents and checks the
`DownloadCleaned` events; it is skipped for clients without the seeding cleanup capability such
as SABnzbd, and aMule rules drop the tracker patterns aMule cannot match.

`malware-blocker-patterns` sets the blocklist URL to `/stress/blocklist-patterns?patterns=N`. The
generated list is deterministic: about 10% are `regex:` lines and the rest mix leading-wildcard,
trailing-wildcard, contains and exact patterns, all matching the same `sample` token as the
default `*sample*` list. The scenario checks the same blocked torrent count as `malware-blocker`.

`orphaned-files` and `hardlinks` use the `/data` volume. The helper fills a downloads folder whose
5% orphan share is not referenced by any mock download and whose other entries live in
torrent-named entries that the mock client reports. `orphaned-files` enables only orphaned files
on each client, waits out the one minute list-load grace period, triggers `DownloadCleaner`, and
checks that exactly the orphan entries moved by counting files under the downloads and orphaned
folders before and after. `hardlinks` runs the helper in hardlink layout, links a fixed share of
files into `/data/media`, enables only unlinked downloads, and reads the qBittorrent category
changes recorded by the mock to check that exactly the completed torrents without hardlinks were
changed. `hardlinks` is skipped for clients other than qBittorrent with a printed reason.

`all-features` configures the download client, arr and all five jobs at once. It seeds orphaned
files, then triggers Queue Cleaner, Malware Blocker, Download Cleaner, Seeker and Custom Format
Score Sync one after another while sampling memory and CPU across the whole span. The report's
`jobDurationsMs` lists each job's duration, and each job's outcome is checked so an idle job fails
the scenario.

`idle` creates the configured instances with every job disabled and samples memory and CPU for
`STRESS_IDLE_SECONDS` without calling the app in between; it checks the configured instance counts,
the sampling duration and `/health` at the end.

`long-run` enables Queue Cleaner, Malware Blocker, Download Cleaner, Seeker and Custom Format
Score Sync on their normal schedules, except Download Cleaner which runs every 5 minutes, and calls every `api-pages` endpoint once per minute for
`STRESS_LONG_RUN_MINUTES`. The report holds `longRunMemoryStartBytes`,
`longRunMemoryAfter10MinutesBytes`, `longRunMemoryEndBytes` and
`longRunMemoryGrowthPerHourSecondHalf`, plus `eventsTableCountsBefore` and
`eventsTableCountsAfter` with the row count of every events table. With `STRESS_MUTATE_MOCK=1`
the mock applies deletes and category changes so strikes and events stop growing on static data.
A job must complete at least once if its schedule fell inside the run. Custom Format
Score Sync runs every 30 minutes, so a shorter run can end without it.
`long-run` is skipped for clients other than qBittorrent with a printed reason.

Every scenario sets the product log level from `STRESS_LOG_LEVEL` through the general settings API
before the measured job and writes the applied level to `summary.json` as `logLevel`.

`api-pages` sends `STRESS_PAGE_REQUESTS` requests per endpoint with `STRESS_PAGE_CONCURRENCY`
workers to the stats, stats timeline, events, filtered events, events timeline, strikes, recent
strikes, search stats, search events and jobs endpoints. It records min, median, p95 and max
latency per endpoint as `api.<endpoint>.*` scenario metrics, and fails when any response is not
200.

`event-cleanup` sets `HistoryRetentionDays` to `STRESS_EVENT_RETENTION_DAYS`, restarts the app and
times until rows older than the retention are gone. `EventCleanupService` runs one pass at startup
and then every 4 hours, so the scenario uses the startup pass. `startup` restarts the app on the
seeded database, times from the process or container start to the first healthy `/health`
response, waits until one minute after start, and samples memory one minute after start. Those
values, the installed app size and the memory measurement description are written to every
report as `appSizeBytes`, `startupMs`, `memoryAfterOneMinuteBytes`, `target` and
`memoryMeasurement`; `startup` fills `memoryAfterOneMinuteBytes` after its one minute wait.

The `seeker-*` scenarios check that the run triggered searches, and the `cfsync-*` scenarios check
that it synced scores.

Every scenario writes `checks` to `summary.json` and exits non-zero when an outcome check fails:
strikes written, items removed, files matched, cleanups published, events pruned, or a healthy
app reached after a real workload.

### Feature subsets

`--features` or `STRESS_FEATURES` runs a comma-separated subset of `all-features`: `queue-cleaner`,
`malware-blocker`, `download-cleaner`, `seeker` and `cfsync`. Unset runs all five; `cfsync`
requires `seeker`. A subset report is named after its features (`all-features (seeker+cfsync)`),
so `--mode summary` and `--mode compare` show each subset as its own scenario.

Each subset needs its own `STRESS_OUTPUT` so its report does not overwrite the full
`all-features` report or another subset:

```sh
make stress-run STRESS_SCENARIO=all-features STRESS_FEATURES=seeker,cfsync \
  STRESS_OUTPUT=stress-reports/cleanuparr-stress/all-features-seeker-cfsync
```

## Metrics and reports

Each run writes `summary.json` and `timeline.csv` under `code/stress-reports/<project>/<scenario>/`.

`summary.json` contains the existing headline memory fields, per-run metrics under `runs` and
min/median/max per metric under `aggregates`:

- Memory from cgroup v2: baseline, peak anon, peak current, peak file, and settled values sampled
  30 seconds after the job ended.
- `cpuTimeMs`: cgroup `cpu.stat` `usage_usec` delta across the job.
- `jobDurationMs`: duration of the latest matching `JobRuns` row (`CompletedAt - StartedAt`) as the
  app reports it. For SQLite the driver queries `/config/events.db` (Python sqlite3 inside the
  container, with a `docker cp` fallback); for Postgres it queries `events.job_runs`.
- `databaseSizeBeforeBytes` / `databaseSizeAfterBytes`: total SQLite database files under `/config`
  (including WAL/SHM) or `pg_database_size(current_database())`.
- `durationMs`: driver wall time from trigger to observed job completion.

`timeline.csv` has `run,timestamp_ms,current_bytes,anon_bytes,file_bytes` columns sampled over the
job and its 30 second settle window.

`--repeat N` runs the scenario N times and reports the aggregated min, median and max for every
metric in `summary.json` and the console.

The driver detects the end of a job from the job's `JobRuns` row, so a fast job does not wait out
a polling grace period. CPU time covers only the job, not the settle window. The driver exits
non-zero when a job times out, never starts, ends as Failed, or when a scenario outcome check
fails.

`make stress-all` runs the full scenario list for one database backend. Each scenario tears down
volumes, seeds a fresh database, starts the stack, runs the driver and tears down again; both
images are built once. At the end `--mode summary --root <reports-dir> <scenario...>` prints one
table with result, check count, key metric and first failure per scenario, and returns non-zero
when any report is missing or failed.

Each report also holds:

- `target`: `container` or `process`.
- `memoryMeasurement`: how memory was read, because cgroup and process RSS are different measures.
- `appSizeBytes`: image size for the container target, or the executable plus files next to it for
  the process target.
- `startupMs`: time from app start to the first healthy answer.
- `memoryAfterOneMinuteBytes`: memory sampled one minute after start by `startup`.

### Comparing reports

```bash
cd backend && dotnet run -c Release --project Cleanuparr.StressTests -- \
  --mode compare --output compare.md \
  build-a=../stress-reports/build-a build-b=../stress-reports/build-b
```

Each `LABEL=ROOT` points at a report root containing `<scenario>/summary.json` (or a
`summary.json` directly). The command writes one Markdown table per scenario with one column per
label. Rows show peak memory, settled memory, CPU time, duration, requests per second and
latency when present, database size, app size, start time and memory after one minute. Repeated
scenarios use the median with lowest and highest in brackets. Missing values show `-`, and failed
checks show `FAIL` with the count instead of being dropped.

## Regression check: large job history (#947)

Commit 651a6eb6 removed the full-history sort behind the last-run lookups. The regression shows
up in scenario `api-pages` on a large seeded events database (`STRESS_SEED_PRESET=large`, 300,000
`job_runs`): the `/api/jobs` page and `/api/v2/stats` page read the same job-run history on every
request. The metrics to compare are the latency fields for those endpoints, `api.jobs.p95`,
`api.jobs.max`, `api.stats.p95` and `api.stats.max`, together with `apiCpuTimeMs` in
`summary.json`. With the bug, these values grow with the job history. With the fix they stay close
to flat.

Compare two app images without touching the branch:

```bash
# baseline image from the commit before the fix
make stress-build-mock STRESS_MOCK_IMAGE=cleanuparr-stress-mock
STRESS_APP_REF=651a6eb6^ STRESS_WORKTREE=/tmp/cleanuparr-before-wt \
  STRESS_APP_IMAGE=cleanuparr-stress-app-before make stress-build-app

# fixed image from HEAD
STRESS_APP_IMAGE=cleanuparr-stress-app-after make stress-build-app

# `make stress` would rebuild the app image, so run the single steps
export STRESS_SCENARIO=api-pages STRESS_SEED_PRESET=large STRESS_DB=sqlite
export STRESS_MOCK_IMAGE=cleanuparr-stress-mock
for side in before after; do
  export STRESS_PROJECT_NAME=regress-$side STRESS_APP_IMAGE=cleanuparr-stress-app-$side
  make stress-seed && make stress-up && make stress-run
  make stress-down
done
```

Read `code/stress-reports/regress-before/api-pages/summary.json` and
`code/stress-reports/regress-after/api-pages/summary.json` and compare `scenarioMetrics`:
`api.jobs.median`, `api.jobs.p95`, `api.jobs.max`, `api.stats.median`, `api.stats.p95`,
`api.stats.max` and `apiCpuTimeMs`.

## Running two stacks side by side

Set different `STRESS_PROJECT_NAME`, `STRESS_APP_PORT`, `STRESS_MOCK_PORT` and `STRESS_POSTGRES_PORT` for each stack.
Compose scopes containers, networks and named volumes by project name; the default image tags,
build worktree and output directory also follow the project name:

```bash
STRESS_PROJECT_NAME=stack-a STRESS_APP_PORT=5001 STRESS_MOCK_PORT=9101 STRESS_POSTGRES_PORT=55433 make stress &
STRESS_PROJECT_NAME=stack-b STRESS_APP_PORT=5002 STRESS_MOCK_PORT=9102 STRESS_POSTGRES_PORT=55434 make stress &
wait
```

## Background: memory sampling

The app-only headline numbers are the highest samples of the `app` container's cgroup v2
`memory.current` and `memory.stat` (`anon`, `file`), read via `docker exec cat` over the job and
its 30 second settle window. They capture resident memory under the real container limits,
including native allocations and thread stacks.

## Seeding

`--mode seed` fills the events database with events, manual events, strikes, download items, job
runs, Seeker history, Seeker cycles, custom format score entries and custom format score history.

```bash
dotnet run --project backend/Cleanuparr.StressTests -- --mode seed \
  --preset large --seed 42 --now 2026-12-01T00:00:00Z --config /tmp/cleanuparr-seed
```

Options:

| Option | Env | Meaning |
| --- | --- | --- |
| `--preset small\|medium\|large` | `STRESS_SEED_PRESET` | Size preset. Default `small`. |
| `--seed N` | `STRESS_SEED` | Deterministic seed. Default `42`. |
| `--now ISO8601` | `STRESS_NOW` | Reference time. Default now (UTC), truncated to microseconds. |
| `--config DIR` | `CLEANUPARR_CONFIG_PATH` | SQLite config directory. Default `/config` in a container. |
| `--db sqlite\|postgres` | `STRESS_DB` / `DATABASE_PROVIDER` | Database backend. |
| `--force` | | Replace existing events rows. Without it the seeder refuses to run when events exist. |
| `--verify` | | Print row counts and checksums without inserting. |
| `--items-<table> N` | `STRESS_ITEMS_<TABLE>` | Override one table count: `events`, `manual-events`, `strikes`, `download-items`, `job-runs`, `seeker-history`, `seeker-cycles`, `cf-entries`, `cf-history`. |

Presets:

| Table | small | medium | large |
| --- | ---: | ---: | ---: |
| events | 10,000 | 100,000 | 1,000,000 |
| manual_events | 100 | 1,000 | 10,000 |
| strikes | 2,500 | 25,000 | 250,000 |
| download_items | 1,000 | 10,000 | 100,000 |
| job_runs | 3,000 | 30,000 | 300,000 |
| seeker_history | 1,000 | 10,000 | 100,000 |
| seeker_cycles | 100 | 1,000 | 10,000 |
| custom_format_score_entries | 1,000 | 10,000 | 100,000 |
| custom_format_score_history | 1,000 | 10,000 | 100,000 |

Rows use deterministic ids and timestamps over the 30 day retention window, with links between
tables and realistic message and title lengths. The same seed, sizes and `--now` produce identical
rows and checksums on SQLite and Postgres; the database schema comes from the real EF migrations
and the `IDatabaseProvider` abstraction. Inserts run in transactions in batches of 5,000 rows.

The seeder writes the SQLite database as root in the seeder container and `make stress-seed`
chowns `/config` to `PUID:PGID` so the app container can open it.

The unit tests for seeder determinism, cgroup metric parsing, process metric parsing, target
selection, comparison tables, library sizes and the mock client replies live in
`Cleanuparr.StressTests.Tests`. Process target tests start a real `--mode mock` process, sample its
memory and CPU, stop it with SIGTERM and check that it is gone. The mock client tests start the
mock in process and read it through the app's real client classes for qBittorrent, Transmission,
Deluge, uTorrent, rTorrent, SABnzbd and aMule.

## The fast-path patch

`stress-fast.patch` makes two changes so the harness can drive jobs that are otherwise gated or
artificially slow:

- Removes the manual-trigger guard on `Seeker` in `JobsController`, so the driver can hit
  `POST /api/jobs/Seeker/trigger` directly.
- Removes the random pre-search jitter from `Seeker.ApplyJitter`, so timings are not distorted.

`CustomFormatScoreSyncer` no longer has a per-series delay in production, so the patch does not
touch it. The patch is applied only inside the throwaway worktree that `stress-build-app` creates
and is never merged or shipped in the release image.
