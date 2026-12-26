import { expect } from '@playwright/test';
import { TEST_CONFIG } from './test-config';
import type { CleanuparrApi } from './api';
import { runJob } from './app-api';
import { configureQuietQueueCleaner } from './queue-check';
import type { LoggedRequest, Mapping, MockServers } from './mocks/wiremock-client';
import { MANUAL_SEARCH_INTERVAL_MINUTES, listSearchEvents, triggerSeeker, type SearchEvent } from './seeker-live';
import {
  applyArrDefaults,
  arrCommandTriggerStub,
  arrMoviesStub,
  arrQualityProfilesStub,
  arrWantedStub,
} from './mocks/arr-stubs';

export const COMMAND_ID = 4242;

const createdInstanceIds: string[] = [];
const cleanupRemovalHashes = new Set<string>();
let savedSearchSettings: Record<string, unknown> | undefined;
let savedQueueCleanerConfig: Record<string, unknown> | undefined;

function snapshotSeekerSettings(config: Record<string, unknown>): Record<string, unknown> {
  return {
    searchEnabled: config.searchEnabled,
    proactiveSearchEnabled: config.proactiveSearchEnabled,
    searchInterval: config.searchInterval,
    selectionStrategy: config.selectionStrategy,
    useRoundRobin: config.useRoundRobin,
    postReleaseGraceHours: config.postReleaseGraceHours,
    quietHoursEnabled: config.quietHoursEnabled,
    quietHoursStart: config.quietHoursStart,
    quietHoursEnd: config.quietHoursEnd,
  };
}

/** Creates a Radarr instance with one searchable movie, so one Seeker run sends one command. */
export async function arrangeSearchableInstance(
  api: CleanuparrApi,
  mocks: MockServers,
  movieTitle: string,
  commandStubs: Parameters<MockServers['arr']['stubMany']>[0],
  instanceOverrides: Record<string, unknown> = {},
): Promise<string> {
  await applyArrDefaults(mocks.arr);
  await mocks.arr.stubMany([
    arrMoviesStub([{ id: 1, title: movieTitle }]),
    arrWantedStub('missing', [{ id: 1 }]),
    arrWantedStub('cutoff', []),
    arrQualityProfilesStub(),
    arrCommandTriggerStub(COMMAND_ID),
    ...commandStubs,
  ]);

  const instance = await (
    await api.arr.createInstance('radarr', {
      name: 'E2E Radarr search flow',
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'e2e-test-key-radarr',
      version: 5,
    })
  ).json();

  createdInstanceIds.push(instance.id);

  const config = await (await api.seeker.getConfig()).json();
  savedSearchSettings ??= snapshotSeekerSettings(config);

  // The arr mock stubs no grab history, so a window would skip the search.
  const instances = config.instances.map((i: { arrInstanceId: string }) =>
    i.arrInstanceId === instance.id
      ? { ...i, enabled: true, monitoredOnly: true, recentGrabWindowHours: 0, ...instanceOverrides }
      : i,
  );

  await api.seeker.updateConfig({
    ...config,
    instances,
    searchEnabled: true,
    proactiveSearchEnabled: true,
    searchInterval: MANUAL_SEARCH_INTERVAL_MINUTES,
  });

  return instance.id;
}

/** Adds an API key header match and priority to a stub, so two instances on one mock get different answers. */
export function arrStubForApiKey(mapping: Mapping, apiKey: string, priority = 1): Mapping {
  return {
    ...mapping,
    request: {
      ...mapping.request,
      headers: {
        ...(mapping.request.headers ?? {}),
        'X-Api-Key': { equalTo: apiKey },
      },
    },
    priority,
  };
}

export function requestApiKey(request: LoggedRequest): string {
  const entry = Object.entries(request.headers).find(([name]) => name.toLowerCase() === 'x-api-key');
  if (!entry) {
    return '';
  }

  return Array.isArray(entry[1]) ? entry[1][0] : entry[1];
}

export interface RadarrInstanceOptions {
  name?: string;
  apiKey?: string;
  version?: number;
  enabled?: boolean;
}

/** Creates a Radarr instance and registers it for the shared teardown. */
export async function createRadarrInstance(
  api: CleanuparrApi,
  options: RadarrInstanceOptions = {},
): Promise<string> {
  const instance = await (
    await api.arr.createInstance('radarr', {
      name: options.name ?? 'E2E Radarr search flow',
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: options.apiKey ?? 'e2e-test-key-radarr',
      version: options.version ?? 5,
      enabled: options.enabled ?? true,
    })
  ).json();

  createdInstanceIds.push(instance.id);
  return instance.id;
}

/** Enables the given Seeker instance configs and applies global and per-instance overrides. */
export async function configureSeekerInstances(
  api: CleanuparrApi,
  instances: Record<string, Record<string, unknown>>,
  config: Record<string, unknown> = {},
): Promise<void> {
  const current = await (await api.seeker.getConfig()).json();
  savedSearchSettings ??= snapshotSeekerSettings(current);

  const updated = await api.seeker.updateConfig({
    ...current,
    searchEnabled: true,
    proactiveSearchEnabled: true,
    searchInterval: MANUAL_SEARCH_INTERVAL_MINUTES,
    ...config,
    instances: current.instances.map((entry: { arrInstanceId: string }) => {
      const overrides = instances[entry.arrInstanceId];
      return overrides === undefined
        ? entry
        : { ...entry, enabled: true, monitoredOnly: true, recentGrabWindowHours: 0, ...overrides };
    }),
  });
  if (!updated.ok) {
    throw new Error(`Seeker config update failed: ${await updated.text()}`);
  }

  const stored = await (await api.seeker.getConfig()).json();
  for (const [key, value] of Object.entries(config)) {
    expect(stored[key], `config override ${key} did not persist`).toEqual(value);
  }

  for (const [instanceId, overrides] of Object.entries(instances)) {
    const entry = stored.instances.find((i: { arrInstanceId: string }) => i.arrInstanceId === instanceId);
    expect(entry, `the Seeker config lost instance ${instanceId}`).toBeTruthy();
    for (const [key, value] of Object.entries(overrides)) {
      expect(entry[key], `instance override ${key} did not persist`).toEqual(value);
    }
  }
}

export interface RemovableQueueRecord {
  id: number;
  title: string;
  downloadId: string;
  movieId: number;
}

/** Serves one failed-import record to one instance, so Queue Cleaner strikes it until removal. */
export function importFailedQueueStub(apiKey: string, record: RemovableQueueRecord): Mapping {
  cleanupRemovalHashes.add(record.downloadId.toLowerCase());

  return {
    request: {
      method: 'GET',
      urlPath: '/api/v3/queue',
      headers: { 'X-Api-Key': { equalTo: apiKey } },
    },
    response: {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        page: 1,
        pageSize: 1,
        totalRecords: 1,
        records: [
          {
            id: record.id,
            movieId: record.movieId,
            title: record.title,
            status: 'completed',
            trackedDownloadStatus: 'warning',
            trackedDownloadState: 'importFailed',
            downloadId: record.downloadId,
            protocol: 'torrent',
            size: 1024,
            sizeleft: 0,
            statusMessages: [
              { title: record.title, messages: ['Unable to import automatically'] },
            ],
          },
        ],
      }),
    },
    priority: 1,
  };
}

export function arrQueueDeleteStubFor(recordId: number, delayMs = 0): Mapping {
  return {
    request: { method: 'DELETE', urlPath: `/api/v3/queue/${recordId}` },
    response: {
      status: 200,
      jsonBody: {},
      ...(delayMs > 0 ? { fixedDelayMilliseconds: delayMs } : {}),
    },
    priority: 1,
  };
}

/** Makes Queue Cleaner strike an import-cleanup record on its next runs and remove it on the third. */
export async function configureQueueCleanerForRemoval(api: CleanuparrApi): Promise<void> {
  savedQueueCleanerConfig ??= await api.queueCleaner.getJsonConfig();

  await configureQuietQueueCleaner(api, {
    failedImport: {
      ...(savedQueueCleanerConfig.failedImport as Record<string, unknown>),
      maxStrikes: 3,
      skipIfNotFoundInClient: false,
      patternMode: 'Include',
      patterns: ['Unable to import automatically'],
    },
  });
}

export async function pendingReplacementSearches(api: CleanuparrApi): Promise<number> {
  const body = await (await api.seeker.getSearchStatsSummary()).json();
  return body.pendingReplacementSearches ?? 0;
}

export async function waitForPendingReplacementSearches(
  api: CleanuparrApi,
  expected: number,
  timeout = 30_000,
): Promise<void> {
  await expect.poll(() => pendingReplacementSearches(api), { timeout }).toBe(expected);
}

/** Runs Queue Cleaner until its third run removes the queued record and queues a replacement search. */
export async function runQueueCleanerRemoval(api: CleanuparrApi, token: string): Promise<void> {
  const before = await pendingReplacementSearches(api);

  for (let strike = 0; strike < 3; strike++) {
    await runJob(token, 'QueueCleaner');
  }

  await waitForPendingReplacementSearches(api, before + 1);
}

async function seekerFinishedRuns(api: CleanuparrApi): Promise<number> {
  const stats = (await (await api.stats.get({ hours: 24 })).json()) as {
    jobs?: { byType?: Record<string, { completed?: number; failed?: number } | undefined> };
  };
  const runs = stats.jobs?.byType?.Seeker;
  return (runs?.completed ?? 0) + (runs?.failed ?? 0);
}

/** Triggers the Seeker and waits until the job run finished without failing. */
export async function triggerSeekerAndWait(api: CleanuparrApi): Promise<void> {
  const before = await seekerFinishedRuns(api);
  await triggerSeeker(api);
  await expect
    .poll(() => seekerFinishedRuns(api), { timeout: 30_000 })
    .toBeGreaterThan(before);

  const job = (await (await api.jobs.get('Seeker')).json()) as {
    lastRunStatus?: string | null;
    lastRunError?: string | null;
  };
  expect(job.lastRunStatus, job.lastRunError ?? 'Seeker run failed').toBe('Completed');
}

export async function waitForSearchEvent(
  api: CleanuparrApi,
  instanceId: string,
  title: string,
  timeout = 30_000,
): Promise<SearchEvent> {
  await expect
    .poll(async () => (await listSearchEvents(api, instanceId)).some((event) => event.itemTitle === title), { timeout })
    .toBe(true);

  const event = (await listSearchEvents(api, instanceId)).find((entry) => entry.itemTitle === title);
  if (!event) {
    throw new Error(`search event for '${title}' vanished`);
  }

  return event;
}

/** Removes the instances and restores the settings the specs changed. */
export async function teardownSearchableInstances(api: CleanuparrApi): Promise<void> {
  for (const id of createdInstanceIds.splice(0)) {
    await api.arr.deleteInstance('radarr', id);
  }

  if (cleanupRemovalHashes.size > 0) {
    const strikes = (await (await api.strikes.list({ pageSize: 200 })).json()) as {
      items?: Array<{ downloadItemId: string; downloadId?: string }>;
    };
    for (const item of strikes.items ?? []) {
      if (cleanupRemovalHashes.has((item.downloadId ?? '').toLowerCase())) {
        await api.strikes.delete(item.downloadItemId);
      }
    }
    cleanupRemovalHashes.clear();
  }

  if (savedQueueCleanerConfig) {
    await api.queueCleaner.updateConfig(savedQueueCleanerConfig);
    savedQueueCleanerConfig = undefined;
  }

  if (savedSearchSettings) {
    const config = await (await api.seeker.getConfig()).json();
    await api.seeker.updateConfig({ ...config, ...savedSearchSettings });
  }
}
