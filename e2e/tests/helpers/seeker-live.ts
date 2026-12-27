import { randomBytes } from 'node:crypto';
import { rmSync, truncateSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { expect } from '@playwright/test';
import { TEST_CONFIG } from './test-config';
import { buildSingleFileTorrent } from './torrent-fixtures';
import type { CleanuparrApi } from './api';
import { buildDownloadClientPayload } from './api/download-client';
import type { ArrType } from './api/arr';
import { LiveArr, indexerMock, liveChaptarr, liveLidarr, liveRadarr, liveSonarr, liveSportarr, liveWhisparr, liveWhisparr2 } from './live-arr';
import { QBittorrentDriver } from './torrent-clients/qbittorrent';
import {
  TORZNAB_AUDIO_CATEGORY,
  TORZNAB_EBOOK_CATEGORY,
  TORZNAB_MOVIE_CATEGORY,
  TORZNAB_TV_CATEGORY,
  TORZNAB_XXX_CATEGORY,
} from './mocks/torznab-stubs';
import { mkdirShared, writeFileShared } from './shared-volume';

/**
 * Shared arrangement for the specs that drive the Seeker against a real arr.
 *
 * tests/live-arr runs against the shipped image and waits for the cron schedule.
 * tests/live-arr-fast runs against a patched image and triggers each run itself.
 */

/** Shortest interval the Seeker config accepts, see Constants.MinSearchIntervalMinutes. */
export const SCHEDULED_SEARCH_INTERVAL_MINUTES = 2;

/**
 * Longest interval the Seeker config accepts.
 *
 * A spec that triggers runs itself must not race a scheduled one.
 * At six hours the schedule never fires inside a test.
 */
export const MANUAL_SEARCH_INTERVAL_MINUTES = 360;

/**
 * How long a scheduled search takes to reach the indexer.
 *
 * The job runs on its cron schedule, not on the trigger, and then adds jitter.
 */
export const SCHEDULED_SEARCH_TIMEOUT = 240_000;

/** Jitter is proportional to the interval and floored at 30s. */
export const TRIGGERED_SEARCH_TIMEOUT = 90_000;

/** The monitor polls once a minute. */
export const TRANSITION_TIMEOUT = 180_000;

/**
 * Makes every release, and so every infohash, unique to this run.
 * An arr refuses to track a download id it has already removed.
 */
export const RUN_TAG = Date.now().toString(36);

export interface SeededArr {
  type: ArrType;
  arr: LiveArr;
  url: string;
  apiKey: string;
  version: number;
  searchMode: 'tvsearch' | 'movie' | 'music' | 'book' | 'search';
  category: number;
  release: string;
  /** Id of the seeded library item, which is always 1 in a freshly restored seed. */
  itemId: number;
  /** The arr endpoint holding that item. */
  itemPath: 'series' | 'movie' | 'artist' | 'author';
  /** Title the seed gave that item. */
  seededTitle: string;
  /** Download client category the arr grabs into, set by the seed. */
  downloadCategory: string;
}

export const SONARR: SeededArr = {
  type: 'sonarr',
  arr: liveSonarr,
  url: TEST_CONFIG.liveArr.sonarrUrl,
  apiKey: TEST_CONFIG.liveArr.sonarrApiKey,
  version: 4,
  searchMode: 'tvsearch',
  category: TORZNAB_TV_CATEGORY,
  release: `Agatha.All.Along.S01E01.1080p.WEB-DL.DDP5.1.H.264-E2E${RUN_TAG}`,
  itemId: 1,
  itemPath: 'series',
  seededTitle: TEST_CONFIG.liveArr.seededSeriesTitle,
  downloadCategory: 'tv-sonarr',
};

export const RADARR: SeededArr = {
  type: 'radarr',
  arr: liveRadarr,
  url: TEST_CONFIG.liveArr.radarrUrl,
  apiKey: TEST_CONFIG.liveArr.radarrApiKey,
  version: 6,
  searchMode: 'movie',
  category: TORZNAB_MOVIE_CATEGORY,
  release: `F1.2025.1080p.WEB-DL.DDP5.1.H.264-E2E${RUN_TAG}`,
  itemId: 1,
  itemPath: 'movie',
  seededTitle: TEST_CONFIG.liveArr.seededMovieTitle,
  downloadCategory: 'radarr',
};

export const WHISPARR: SeededArr = {
  type: 'whisparr',
  arr: liveWhisparr,
  url: TEST_CONFIG.liveArr.whisparrUrl,
  apiKey: TEST_CONFIG.liveArr.whisparrApiKey,
  version: 3,
  searchMode: 'movie',
  category: TORZNAB_XXX_CATEGORY,
  release: `Package.Holiday.2004.1080p.WEB-DL.x264-E2E${RUN_TAG}`,
  itemId: 1,
  itemPath: 'movie',
  seededTitle: TEST_CONFIG.liveArr.seededWhisparrTitle,
  downloadCategory: 'whisparr',
};

export const WHISPARR2: SeededArr = {
  type: 'whisparr',
  arr: liveWhisparr2,
  url: TEST_CONFIG.liveArr.whisparr2Url,
  apiKey: TEST_CONFIG.liveArr.whisparr2ApiKey,
  version: 2,
  // Its category is outside the TV range, so Whisparr v2 sends a plain search.
  searchMode: 'search',
  category: TORZNAB_XXX_CATEGORY,
  release: `Tushy.18.01.01.Jane.Doe.Scene.183.XXX.1080p.WEB-DL-E2E${RUN_TAG}`,
  itemId: TEST_CONFIG.whisparr2Seed.siteId,
  itemPath: 'series',
  seededTitle: TEST_CONFIG.liveArr.seededWhisparr2Title,
  downloadCategory: 'whisparr2',
};

export const LIDARR: SeededArr = {
  type: 'lidarr',
  arr: liveLidarr,
  url: TEST_CONFIG.liveArr.lidarrUrl,
  apiKey: TEST_CONFIG.liveArr.lidarrApiKey,
  version: 3,
  searchMode: 'music',
  category: TORZNAB_AUDIO_CATEGORY,
  release: `${TEST_CONFIG.liveArr.seededArtistName} - ${TEST_CONFIG.liveArr.seededAlbumTitle} (1994) [FLAC]-E2E${RUN_TAG}`,
  itemId: 1,
  itemPath: 'artist',
  seededTitle: TEST_CONFIG.liveArr.seededArtistName,
  downloadCategory: 'lidarr',
};

export const CHAPTARR: SeededArr = {
  type: 'chaptarr',
  arr: liveChaptarr,
  url: TEST_CONFIG.liveArr.chaptarrUrl,
  apiKey: TEST_CONFIG.liveArr.chaptarrApiKey,
  version: 0.9,
  searchMode: 'book',
  category: TORZNAB_EBOOK_CATEGORY,
  release: `${TEST_CONFIG.liveArr.seededAuthorName} - ${TEST_CONFIG.liveArr.seededBookTitle} (2015) [EPUB]-E2E${RUN_TAG}`,
  itemId: 1,
  itemPath: 'author',
  seededTitle: TEST_CONFIG.liveArr.seededAuthorName,
  downloadCategory: 'chaptarr',
};

export const SPORTARR: SeededArr = {
  type: 'sportarr',
  arr: liveSportarr,
  url: TEST_CONFIG.liveArr.sportarrUrl,
  apiKey: TEST_CONFIG.liveArr.sportarrApiKey,
  version: 4,
  // Sportarr sends a plain search, never tvsearch.
  searchMode: 'search',
  category: TORZNAB_TV_CATEGORY,
  release: `UFC Fight Night 232 Allen vs Craig 1080p WEB h264-E2E${RUN_TAG}`,
  itemId: 1,
  itemPath: 'series',
  seededTitle: TEST_CONFIG.liveArr.seededLeagueName,
  downloadCategory: 'sportarr',
};

/** Event ids in the Sportarr seed, see e2e/scripts/seed-arr.sh. */
export const SPORTARR_EVENTS = {
  missing: 1,
  belowCutoff: 2,
  grabbable: 4,
  postponed: 5,
  inUnmonitoredLeague: 6,
};

export async function setSportarrEventsMonitored(eventIds: number[], monitored: boolean): Promise<void> {
  await SPORTARR.arr.put('/api/v3/episode/monitor', { episodeIds: eventIds, monitored });
}

/** Leaves the grabbable event as the only one the Seeker can pick. */
export async function isolateSportarrGrabbableEvent(): Promise<void> {
  await setSportarrEventsMonitored(
    [SPORTARR_EVENTS.missing, SPORTARR_EVENTS.belowCutoff, SPORTARR_EVENTS.inUnmonitoredLeague],
    false,
  );
}

export async function restoreSportarrEvents(): Promise<void> {
  await setSportarrEventsMonitored(
    [
      SPORTARR_EVENTS.missing,
      SPORTARR_EVENTS.belowCutoff,
      SPORTARR_EVENTS.grabbable,
      SPORTARR_EVENTS.postponed,
      SPORTARR_EVENTS.inUnmonitoredLeague,
    ],
    true,
  );
}

export const qbittorrent = new QBittorrentDriver();

/** Outside the qBittorrent save path, so a decoy download never finds its data. */
const DECOY_DIR = resolve(__dirname, '..', '..', 'test-data', 'torznab-src');

export interface SearchEvent {
  id: string;
  itemTitle: string;
  searchStatus: string | null;
  isDryRun: boolean;
  grabbedItems: string[] | null;
  searchReason: string;
  searchType: string;
  contentKind: string | null;
}

export async function listSearchEvents(api: CleanuparrApi, instanceId: string): Promise<SearchEvent[]> {
  const res = await api.seeker.getSearchEvents({ page: '1', pageSize: '50', instanceId });
  const body = await res.json();
  return body.items ?? body.records ?? body;
}

export async function firstSearchEvent(api: CleanuparrApi, instanceId: string): Promise<SearchEvent | undefined> {
  return (await listSearchEvents(api, instanceId))[0];
}

export interface SeekerOverrides {
  instance?: Record<string, unknown>;
  config?: Record<string, unknown>;
}

/** Tracks what each spec created so the shared teardown can undo it. */
export const createdInstances: Array<{ type: ArrType; id: string }> = [];

let savedConfig: Record<string, unknown> | undefined;

/** Registers the instance with Cleanuparr and turns the Seeker on for it. */
export async function arrangeInstance(
  api: CleanuparrApi,
  target: SeededArr,
  overrides: SeekerOverrides = {},
): Promise<string> {
  const instance = await (
    await api.arr.createInstance(target.type, {
      name: `E2E live ${target.type}`,
      url: target.url,
      apiKey: target.apiKey,
      version: target.version,
    })
  ).json();

  createdInstances.push({ type: target.type, id: instance.id });

  const config = await (await api.seeker.getConfig()).json();
  // searchInterval is deliberately absent.
  // Restoring a short one re-arms the cron between tests, which then races them.
  savedConfig ??= {
    searchEnabled: config.searchEnabled,
    proactiveSearchEnabled: config.proactiveSearchEnabled,
    selectionStrategy: config.selectionStrategy,
    useRoundRobin: config.useRoundRobin,
    postReleaseGraceHours: config.postReleaseGraceHours,
    quietHoursEnabled: config.quietHoursEnabled,
    quietHoursStart: config.quietHoursStart,
    quietHoursEnd: config.quietHoursEnd,
  };

  const instances = config.instances.map((i: { arrInstanceId: string }) =>
    i.arrInstanceId === instance.id
      ? {
          ...i,
          enabled: true,
          monitoredOnly: true,
          minCycleTimeDays: 0,
          // Grabs from earlier specs stay in the arr's history for the whole suite run.
          recentGrabWindowHours: 0,
          ...overrides.instance,
        }
      : i,
  );

  const updated = await api.seeker.updateConfig({
    ...config,
    instances,
    searchEnabled: true,
    proactiveSearchEnabled: true,
    searchInterval: MANUAL_SEARCH_INTERVAL_MINUTES,
    ...overrides.config,
  });

  // A rejected update leaves the Seeker on its old settings and the test just times out.
  if (!updated.ok) {
    throw new Error(`Seeker config update failed: ${await updated.text()}`);
  }

  // An override the API drops would make a test pass for the wrong reason.
  const stored = await (await api.seeker.getConfig()).json();
  const storedInstance = stored.instances.find(
    (i: { arrInstanceId: string }) => i.arrInstanceId === instance.id,
  );

  expect(storedInstance, `the Seeker config lost instance ${instance.id}`).toBeTruthy();
  for (const [key, value] of Object.entries(overrides.instance ?? {})) {
    expect(storedInstance[key], `instance override ${key} did not persist`).toEqual(value);
  }
  for (const [key, value] of Object.entries(overrides.config ?? {})) {
    expect(stored[key], `config override ${key} did not persist`).toEqual(value);
  }

  return instance.id;
}

/** Patches one already-arranged instance's settings and asserts the update stuck. */
export async function updateInstance(
  api: CleanuparrApi,
  instanceId: string,
  patch: Record<string, unknown>,
): Promise<void> {
  const config = await (await api.seeker.getConfig()).json();
  const instances = config.instances.map((i: { arrInstanceId: string }) =>
    i.arrInstanceId === instanceId ? { ...i, ...patch } : i,
  );

  const updated = await api.seeker.updateConfig({ ...config, instances });
  if (!updated.ok) {
    throw new Error(`Seeker config update failed: ${await updated.text()}`);
  }
}

/** Removes the instances and restores the settings the specs changed. */
export async function teardownInstances(api: CleanuparrApi): Promise<void> {
  for (const instance of createdInstances.splice(0)) {
    await api.arr.deleteInstance(instance.type, instance.id);
  }

  if (savedConfig) {
    const config = await (await api.seeker.getConfig()).json();
    await api.seeker.updateConfig({ ...config, ...savedConfig });
  }
}

/**
 * Every library item, as the arr returns it.
 *
 * Nothing else puts an arr back: the seed is copied in before the containers start.
 * A spec takes this in its setup and restores it in its teardown.
 */
export async function snapshotLibrary(target: SeededArr): Promise<Array<Record<string, unknown>>> {
  return target.arr.get<Array<Record<string, unknown>>>(`/api/${target.arr.apiVersion}/${target.itemPath}`);
}

/**
 * Writes every item back, because a no-op PUT costs less than a diff.
 *
 * A PUT cannot restore an item a spec added or removed.
 * Adding one back would send the arr to TMDB or Skyhook, which the seed avoids.
 * So this fails loudly instead of leaking the change into the next spec.
 */
export async function restoreLibrary(target: SeededArr, snapshot: Array<Record<string, unknown>>): Promise<void> {
  for (const item of snapshot) {
    await target.arr.put(`/api/${target.arr.apiVersion}/${target.itemPath}/${item.id}`, item);
  }

  const restored = await snapshotLibrary(target);
  const expected = snapshot.map((item) => Number(item.id)).sort((a, b) => a - b);
  const actual = restored.map((item) => Number(item.id)).sort((a, b) => a - b);

  expect(actual, `the ${target.type} library gained or lost items, which a PUT cannot restore`).toEqual(expected);
}

/**
 * Waits for the grabbed torrent to reach the arr's queue.
 *
 * The arr only tracks a grab on its own one-minute refresh, so this drives it.
 * The Cleanuparr monitor reads that queue the moment the command completes.
 */
export async function waitForArrQueue(arr: LiveArr, downloadId: string, timeoutMs: number): Promise<void> {
  const start = Date.now();

  while (Date.now() - start < timeoutMs) {
    const records = await arr.queue();
    if (records.some((record) => record.downloadId.toUpperCase() === downloadId)) {
      return;
    }

    await arr.refreshMonitoredDownloads();
    await new Promise((resolve) => setTimeout(resolve, 1_000));
  }

  throw new Error(`Download ${downloadId} never reached the queue on ${arr.url}`);
}

/**
 * Empties every arr queue and the download client.
 *
 * The Seeker skips an item that is already downloading.
 * The client is purged first, or the arr re-adds the torrent on its next refresh.
 */
export async function resetDownloads(): Promise<void> {
  await qbittorrent.clearAllTorrents();
  await Promise.all([
    liveSonarr.clearQueue(),
    liveRadarr.clearQueue(),
    liveWhisparr.clearQueue(),
    liveWhisparr2.clearQueue(),
    liveLidarr.clearQueue(),
    liveChaptarr.clearQueue(),
    liveSportarr.clearQueue(),
  ]);
  await Promise.all([
    waitForEmptyQueue(liveSonarr),
    waitForEmptyQueue(liveRadarr),
    waitForEmptyQueue(liveWhisparr),
    waitForEmptyQueue(liveWhisparr2),
    waitForEmptyQueue(liveLidarr),
    waitForEmptyQueue(liveChaptarr),
    waitForEmptyQueue(liveSportarr),
  ]);
}

async function waitForEmptyQueue(arr: LiveArr, timeoutMs = 120_000): Promise<void> {
  const start = Date.now();

  while (Date.now() - start < timeoutMs) {
    await arr.refreshMonitoredDownloads();
    await new Promise((resolve) => setTimeout(resolve, 1_000));

    if ((await arr.queue()).length === 0) {
      return;
    }

    await arr.clearQueue();
  }

  throw new Error(`Queue on ${arr.url} did not drain`);
}

/** Restores the indexer's file-based mappings and clears every download. */
export async function resetLiveArrState(): Promise<void> {
  await indexerMock.resetAll();
  await qbittorrent.ready();
  await resetDownloads();
}

/**
 * Fills an arr's queue with downloads that belong to nothing in its library.
 *
 * The arr lists them because Cleanuparr asks for unknown items too.
 * They stall with everything left to download, so they count as active.
 */
export async function addDecoyDownloads(target: SeededArr, count: number): Promise<void> {
  for (let i = 0; i < count; i++) {
    const torrent = buildSingleFileTorrent(
      DECOY_DIR,
      `E2E.Decoy.${RUN_TAG}.${i}`,
      16_384,
      'http://127.0.0.1:6969/announce',
    );

    await qbittorrent.addStalledTorrent({
      metainfo: torrent.metainfo,
      savePath: '/downloads',
      category: target.downloadCategory,
    });
  }

  // Wait on what Cleanuparr counts: the records with bytes left.
  // totalRecords also counts a finished record, which never fills a slot.
  await expect
    .poll(async () => {
      await target.arr.refreshMonitoredDownloads();
      return activeQueueCount(target);
    }, { timeout: 90_000 })
    .toBeGreaterThanOrEqual(count);
}

/** Queues magnets that never get metadata, so the arr reports them downloading with sizeleft 0. */
export async function addMetadataDecoys(target: SeededArr, count: number): Promise<void> {
  await Promise.all(
    Array.from({ length: count }, (_, i) => {
      const hash = randomBytes(20).toString('hex');
      const magnetUri = `magnet:?xt=urn:btih:${hash}&dn=E2E.Metadata.${RUN_TAG}.${i}&tr=http://127.0.0.1:6969/announce`;

      return qbittorrent.addMagnet({ magnetUri, savePath: '/downloads', category: target.downloadCategory });
    }),
  );

  await expect
    .poll(async () => {
      await target.arr.refreshMonitoredDownloads();
      const records = await target.arr.queue();
      return records.filter(
        (record) => record.downloadId && record.sizeleft === 0 && record.trackedDownloadState === 'downloading',
      ).length;
    }, { timeout: 90_000 })
    .toBe(count);
}

/** Records with bytes left, across every page of the queue. */
async function activeQueueCount(target: SeededArr): Promise<number> {
  let active = 0;
  let seen = 0;
  let page = 1;

  while (true) {
    const body = await target.arr.queuePage(page);
    const records = body.records ?? [];

    if (records.length === 0) {
      return active;
    }

    active += records.filter((record) => record.sizeleft > 0).length;
    seen += records.length;

    if (seen >= body.totalRecords) {
      return active;
    }

    page++;
  }
}

/**
 * Runs the Seeker and asserts it searched nothing.
 *
 * With the jitter patch a run reaches its search within seconds.
 */
export async function expectNoSearch(api: CleanuparrApi, instanceId: string, waitMs = 20_000, searchesSoFar = 0): Promise<void> {
  await triggerSeeker(api);
  await new Promise((resolve) => setTimeout(resolve, waitMs));

  expect(await listSearchEvents(api, instanceId)).toHaveLength(searchesSoFar);
}

/** Tracks what arrangeQueueCleaner created, so the teardown can undo it. */
const createdCleanerRules: string[] = [];
const createdDownloadClients: string[] = [];

let savedCleanerConfig: Record<string, unknown> | undefined;

/** The cleaner reads the download client directly, so Cleanuparr needs one too. */
export async function arrangeQueueCleaner(api: CleanuparrApi): Promise<void> {
  const client = await (
    await api.downloadClient.create(
      buildDownloadClientPayload('qbittorrent', {
        name: 'e2e-live-qbittorrent',
        host: 'http://localhost:8090',
        username: 'admin',
        password: 'adminadmin',
      }),
    )
  ).json();

  expect(client.id, 'the download client should have been created').toBeTruthy();
  createdDownloadClients.push(client.id);

  const config = await (await api.queueCleaner.getConfig()).json();
  savedCleanerConfig ??= config;

  const enabled = await api.queueCleaner.updateConfig({ ...config, enabled: true });
  expect(enabled.ok, `queue cleaner updateConfig: ${enabled.status}`).toBe(true);
}

/** A rule that strikes every stalled download, whatever its tracker or progress. */
export async function createStallRule(api: CleanuparrApi, maxStrikes: number): Promise<string> {
  const rule = await (
    await api.queueCleaner.createRule('stall', {
      name: 'e2e-live-stall',
      enabled: true,
      maxStrikes,
      privacyType: 'Both',
      minCompletionPercentage: 0,
      maxCompletionPercentage: 100,
      deletePrivateTorrentsFromClient: true,
      changeCategory: false,
      resetStrikesOnProgress: false,
      minimumProgress: null,
    })
  ).json();

  expect(rule.id, 'the stall rule should have been created').toBeTruthy();
  createdCleanerRules.push(rule.id);

  return rule.id;
}

/**
 * Removes the rules, the client and the strikes that arrangeQueueCleaner left.
 *
 * A leftover strike would discount a download in the next spec of the folder.
 */
export async function teardownQueueCleaner(api: CleanuparrApi): Promise<void> {
  for (const id of createdCleanerRules.splice(0)) {
    await api.queueCleaner.deleteRule('stall', id);
  }

  for (const id of createdDownloadClients.splice(0)) {
    await api.downloadClient.delete(id);
  }

  const struck = await (await api.strikes.list({ pageSize: 200 })).json();
  for (const item of struck.items ?? []) {
    await api.strikes.delete(item.downloadItemId);
  }

  if (savedCleanerConfig) {
    await api.queueCleaner.updateConfig(savedCleanerConfig);
    savedCleanerConfig = undefined;
  }
}

/**
 * Runs the Seeker now instead of waiting for its schedule.
 *
 * The shipped build rejects this, so a failure means the image is not patched.
 * See e2e/patches and `make up-arr-fast`.
 */
export async function triggerSeeker(api: CleanuparrApi): Promise<void> {
  const res = await api.jobs.trigger('Seeker');

  expect(
    res.ok,
    `Triggering the Seeker failed with ${res.status}. Did you start the stack with 'make up-arr-fast'?`,
  ).toBe(true);
}

/** The stock HD-1080p profile in both arrs, whose cutoff is Bluray-1080p. */
export const HD_1080P_PROFILE = 4;

/** Allowed by that profile and below its cutoff, so the import counts as upgradable. */
const IMPORTED_MOVIE_FILE = 'F1 (2025) WEBDL-1080p.mkv';

/** The arr ignores a file small enough to look like a sample. */
const FILE_SIZE_BYTES = 300 * 1024 * 1024;

const MOVIES_DIR = resolve(__dirname, '..', '..', 'test-data', 'radarr-movies');

interface Movie {
  id: number;
  path: string;
  hasFile: boolean;
  qualityProfileId: number;
  movieFile?: { id: number; qualityCutoffNotMet: boolean };
}

export type ProfileChanges = { upgradeAllowed: boolean; cutoffFormatScore?: number };

function movieFolder(movie: Movie): string {
  return join(MOVIES_DIR, movie.path.replace(/^\/movies\/?/, ''));
}

export function writeFakeVideo(folder: string, name: string): void {
  mkdirShared(folder);
  const file = join(folder, name);
  writeFileShared(file, Buffer.alloc(0));
  truncateSync(file, FILE_SIZE_BYTES);
}

/** Gives the seeded movie a real file that sits below the profile cutoff. */
export async function importLowQualityMovie(profileChanges: ProfileChanges): Promise<Movie> {
  const movie = await RADARR.arr.get<Movie>(`/api/v3/movie/${RADARR.itemId}`);
  const profile = await RADARR.arr.get<Record<string, unknown>>(`/api/v3/qualityprofile/${HD_1080P_PROFILE}`);

  await RADARR.arr.put(`/api/v3/qualityprofile/${HD_1080P_PROFILE}`, { ...profile, ...profileChanges });
  await RADARR.arr.put(`/api/v3/movie/${RADARR.itemId}`, { ...movie, qualityProfileId: HD_1080P_PROFILE });

  writeFakeVideo(movieFolder(movie), IMPORTED_MOVIE_FILE);

  await RADARR.arr.post('/api/v3/command', { name: 'RescanMovie', movieIds: [RADARR.itemId] });

  await expect
    .poll(async () => (await RADARR.arr.get<Movie>(`/api/v3/movie/${RADARR.itemId}`)).hasFile, { timeout: 90_000 })
    .toBe(true);

  return RADARR.arr.get<Movie>(`/api/v3/movie/${RADARR.itemId}`);
}

/** Runs even when no test imported anything, because a half-done import still leaves a file. */
export async function dropImportedMovie(): Promise<void> {
  const movie = await RADARR.arr.get<Movie>(`/api/v3/movie/${RADARR.itemId}`);

  if (movie.movieFile) {
    await RADARR.arr.delete(`/api/v3/moviefile/${movie.movieFile.id}`);
  }

  rmSync(movieFolder(movie), { recursive: true, force: true });
}
