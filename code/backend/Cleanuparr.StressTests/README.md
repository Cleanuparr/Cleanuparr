# Cleanuparr.StressTests

A container-based harness for measuring the real memory footprint of
`Seeker` and `CustomFormatScoreSyncer` under large-library loads, using the
actual production Docker image rather than an in-process test host.

This project is deliberately excluded from `dotnet test` discovery. It's a
console app with two modes, described below.

## The two modes

- `--mode mock`: an env-driven Kestrel server that generates and streams
  fake Sonarr/Radarr JSON. This is what runs inside the `mock-arr`
  container.
- `--mode driver`: a host-side orchestrator. It seeds arr/download-client
  config into the running app via its REST API, triggers the target job,
  polls the app container's memory, and writes a report.

`Program.cs` dispatches on `--mode`; there's no other entry point.

## Topology

`docker-compose.stress.yml` defines two containers:

- `mock-arr` (image `cleanuparr-stress-mock`): serves generated Sonarr and
  Radarr library data, sized by `STRESS_SERIES` / `STRESS_MOVIES`.
- `app` (image `cleanuparr-stress-app`): the real production image, built
  from a throwaway git worktree with `stress-fast.patch` applied (see
  below), memory-limited via `STRESS_MEM_LIMIT` (default `512m`).

The driver itself runs on the host, not in a container. It talks to `app`
over its published REST port and to Docker directly to read memory stats.

## Running

All commands run from the `code` directory. Both image builds pull the
private FLM.QBittorrent / FLM.Transmission feed, so `PACKAGES_USERNAME` and
`PACKAGES_PAT` must be set:

```bash
export PACKAGES_USERNAME=... PACKAGES_PAT=...
make stress
```

`make stress` chains the full pipeline: `stress-build-mock`,
`stress-build-app`, `stress-up`, `stress-run`, `stress-down`. Each is also a
standalone target, useful for iterating without rebuilding images every
time:

| Target | Does |
| --- | --- |
| `stress-build-mock` | Builds the `cleanuparr-stress-mock` image. |
| `stress-build-app` | Creates a throwaway worktree at `HEAD`, applies `stress-fast.patch`, builds `cleanuparr-stress-app` from it. |
| `stress-up` | Starts both containers via `docker-compose.stress.yml`. |
| `stress-run` | Runs the driver (`--mode driver`) against the running containers. |
| `stress-down` | Tears down the containers and removes the worktree. |

Override with environment variables: `STRESS_SCENARIO` (default
`cfsync-sonarr`), `STRESS_SERIES` / `STRESS_MOVIES` (default `1000` each),
`STRESS_MEM_LIMIT` (default `512m`), `STRESS_OUTPUT` (default
`stress-reports/<scenario>`).

## Scenarios

| `STRESS_SCENARIO` | Arr type | Job |
| --- | --- | --- |
| `seeker-sonarr` | sonarr | `Seeker` |
| `seeker-radarr` | radarr | `Seeker` |
| `cfsync-sonarr` | sonarr | `CustomFormatScoreSyncer` |
| `cfsync-radarr` | radarr | `CustomFormatScoreSyncer` |

## Reports

Each run writes `summary.json` and `timeline.csv` under
`code/stress-reports/<scenario>/`. These are generated artifacts and are
gitignored, not committed.

`summary.json` carries the headline `peakBytes` plus run metadata
(`scenario`, `gitSha`, timings). `timeline.csv` is a `memory.current`
sample series over the run, useful for spotting the shape of the curve
(e.g. a steady climb vs. a spike-and-release).

## What `memory.peak` means

The app-only headline number is the `app` container's cgroup v2
`memory.peak`, read via `docker exec`. This is the actual resident memory
of the real production process under real container limits, not a managed
heap estimate, so it captures native allocations, thread stacks, and
everything else a process actually costs, not just what .NET's GC tracks.

For reference, a 200-series smoke run measured peaks around 354 MB for
`cfsync-sonarr` and 375 MB for `seeker-sonarr`.

## The fast-path patch

`stress-fast.patch` makes two changes so the harness can drive jobs that
are otherwise gated or artificially slow:

- Removes the manual-trigger guard on `Seeker` in `JobsController`, so the
  driver can hit `POST /api/jobs/Seeker/trigger` directly.
- Removes `CustomFormatScoreSyncer`'s artificial per-series delay, so a
  large-library run finishes in a reasonable time instead of being
  rate-limited by design.

This patch is applied only inside the throwaway worktree that
`stress-build-app` creates, and is never merged into `main` or shipped in
the release image. The product intentionally has no built-in stress
affordance: end users should never be able to force-trigger `Seeker` or
disable its rate limiting from the outside.
