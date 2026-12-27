import { expect } from '@playwright/test';
import { randomBytes } from 'node:crypto';
import { ArrStubs } from './mocks';
import type { Mapping, MockServers, WireMockClient } from './mocks';
import type { ArrType, CleanuparrApi, QueueRuleKind } from './api';
import { buildDownloadClientPayload, type DownloadClientPayload } from './api/download-client';
import { TEST_CONFIG, farFutureCron } from './test-config';

export interface MockQbitFile {
  name: string;
  priority?: number;
  size?: number;
}

export interface MockQbitTorrent {
  hash: string;
  name: string;
  state?: string;
  /** Fraction, 0 to 1. */
  progress: number;
  downloadSpeed?: number;
  eta?: number;
  size?: number;
  downloaded?: number;
  isPrivate?: boolean;
  category?: string;
  tags?: string[];
  files?: MockQbitFile[];
}

function qbitTorrentMappings(torrent: MockQbitTorrent, priority: number): Mapping[] {
  const size = torrent.size ?? 100_000;
  const hashQuery = { hash: { equalTo: torrent.hash } };

  return [
    {
      request: {
        method: 'GET',
        urlPath: '/api/v2/torrents/info',
        queryParameters: { hashes: { equalTo: torrent.hash } },
      },
      response: {
        status: 200,
        jsonBody: [
          {
            hash: torrent.hash,
            name: torrent.name,
            size,
            progress: torrent.progress,
            dlspeed: torrent.downloadSpeed ?? 0,
            ...(torrent.eta !== undefined ? { eta: torrent.eta } : {}),
            upspeed: 0,
            ...(torrent.eta !== undefined ? { eta: torrent.eta } : {}),
            ratio: 0,
            state: torrent.state ?? 'downloading',
            category: torrent.category ?? '',
            tags: (torrent.tags ?? []).join(', '),
            save_path: '/downloads',
            downloaded: torrent.downloaded ?? 0,
            total_size: size,
          },
        ],
      },
      priority,
    },
    {
      request: { method: 'GET', urlPath: '/api/v2/torrents/properties', queryParameters: hashQuery },
      response: {
        status: 200,
        jsonBody: {
          save_path: '/downloads',
          total_size: size,
          is_private: torrent.isPrivate ?? false,
        },
      },
      priority,
    },
    {
      request: { method: 'GET', urlPath: '/api/v2/torrents/trackers', queryParameters: hashQuery },
      response: {
        status: 200,
        jsonBody: [{ url: 'https://tracker.invalid/announce', status: 2, num_peers: 0, num_seeds: 0, msg: '' }],
      },
      priority,
    },
    {
      request: { method: 'GET', urlPath: '/api/v2/torrents/files', queryParameters: hashQuery },
      response: {
        status: 200,
        jsonBody: (torrent.files ?? [{ name: 'video.mkv' }]).map((file, index) => ({
          name: file.name,
          size: file.size ?? 1024,
          progress: 1,
          priority: file.priority ?? 1,
          index,
        })),
      },
      priority,
    },
  ];
}

/** Serves the qBittorrent endpoints Queue Cleaner and Malware Blocker read. */
export async function stubQbitMock(client: WireMockClient, torrents: MockQbitTorrent[], priority = 5): Promise<void> {
  const mappings: Mapping[] = [
    {
      request: { method: 'GET', urlPath: '/api/v2/transfer/speedLimitsMode' },
      response: { status: 200, body: '0', headers: { 'Content-Type': 'text/plain' } },
      priority,
    },
    {
      request: { method: 'POST', urlPath: '/api/v2/torrents/setFilePriority' },
      response: { status: 200 },
      priority,
    },
  ];

  for (const torrent of torrents) {
    mappings.push(...qbitTorrentMappings(torrent, priority));
  }

  await client.stubMany(mappings);
}

export interface QueueRecordSpec {
  id: number;
  title: string;
  downloadId: string;
  protocol?: string;
  seriesId?: number;
  episodeId?: number;
  movieId?: number;
  seasonNumber?: number;
  status?: string;
  trackedDownloadStatus?: string;
  trackedDownloadState?: string;
  statusMessages?: Array<{ title: string; messages: string[] }>;
  size?: number;
  sizeleft?: number;
  downloadClient?: string;
}

export function queueBody(records: QueueRecordSpec[]): string {
  return JSON.stringify({
    page: 1,
    pageSize: Math.max(records.length, 1),
    totalRecords: records.length,
    records: records.map((record) => ({
      protocol: 'torrent',
      status: 'downloading',
      trackedDownloadStatus: 'ok',
      trackedDownloadState: 'downloading',
      size: 0,
      sizeleft: 0,
      ...record,
    })),
  });
}

export async function stubArrQueue(mocks: MockServers, records: QueueRecordSpec[]): Promise<void> {
  await ArrStubs.applyArrDefaults(mocks.arr);
  const queue = { ...ArrStubs.arrRawQueueStub(queueBody(records)), priority: 1 };
  const remove = { ...ArrStubs.arrQueueDeleteStub(), priority: 1 };
  await mocks.arr.stubMany([queue, remove]);
}

export interface QueueDeleteCall {
  id: number;
  removeFromClient: boolean;
  blocklist: boolean;
  changeCategory: boolean;
}

export async function queueDeletes(client: WireMockClient): Promise<QueueDeleteCall[]> {
  const requests = await client.findRequests({ method: 'DELETE', urlPattern: '/api/v3/queue/.*' });

  return requests.map((request) => {
    const parsed = new URL(`http://stub${request.url}`);
    return {
      id: Number(parsed.pathname.split('/').pop()),
      removeFromClient: parsed.searchParams.get('removeFromClient') === 'true',
      blocklist: parsed.searchParams.get('blocklist') === 'true',
      changeCategory: parsed.searchParams.get('changeCategory') === 'true',
    };
  });
}

export interface ApiEvent {
  eventType?: string;
  itemHash?: string;
  itemTitle?: string;
  strikeCount?: number;
  deleteReason?: string;
  removeFromClient?: boolean;
  isDryRun?: boolean;
}

async function queryEvents(api: CleanuparrApi, eventType: string): Promise<ApiEvent[]> {
  const res = await api.events.list({ eventType, page: 1, pageSize: 500 });
  if (!res.ok) {
    throw new Error(`events query failed: ${res.status} ${await res.text()}`);
  }

  const body: { items?: ApiEvent[] } = await res.json();
  return body.items ?? [];
}

export async function eventsFor(api: CleanuparrApi, eventType: string, hash: string): Promise<ApiEvent[]> {
  const events = await queryEvents(api, eventType);
  return events.filter((event) => (event.itemHash ?? '').toLowerCase() === hash.toLowerCase());
}

export async function waitForEventCount(
  api: CleanuparrApi,
  eventType: string,
  hash: string,
  count: number,
  timeout = 30_000,
): Promise<void> {
  await expect
    .poll(async () => (await eventsFor(api, eventType, hash)).length, {
      message: `expected ${count} ${eventType} event(s) for ${hash}`,
      timeout,
    })
    .toBe(count);
}

export function uniqueHash(): string {
  return randomBytes(20).toString('hex');
}

async function deleteAllInstances(api: CleanuparrApi, type: ArrType): Promise<void> {
  const config = (await (await api.arr.getConfig(type)).json()) as { instances?: Array<{ id: string }> };
  for (const instance of config.instances ?? []) {
    await api.arr.deleteInstance(type, instance.id);
  }
}

async function deleteAllDownloadClients(api: CleanuparrApi): Promise<void> {
  const body = (await (await api.downloadClient.list()).json()) as { clients?: Array<{ id: string }> };
  for (const client of body.clients ?? []) {
    await api.downloadClient.delete(client.id);
  }
}

async function deleteAllQueueRules(api: CleanuparrApi, kind: QueueRuleKind): Promise<void> {
  const rules = (await (await api.queueCleaner.listRules(kind)).json()) as Array<{ id: string }>;
  for (const rule of rules) {
    await api.queueCleaner.deleteRule(kind, rule.id);
  }
}

export interface QueueCheckInstance {
  type: ArrType;
  name: string;
  url: string;
}

/** Saves a Queue Cleaner config that never fires and collects no strikes, applying nested overrides. */
export async function configureQuietQueueCleaner(
  api: CleanuparrApi,
  overrides: Record<string, unknown> = {},
): Promise<void> {
  const current = await api.queueCleaner.getJsonConfig();
  const failedImport = {
    ...(current.failedImport as Record<string, unknown>),
    maxStrikes: 0,
    ...(overrides.failedImport as Record<string, unknown> | undefined),
  };
  const errored = {
    ...(current.errored as Record<string, unknown>),
    maxStrikes: 0,
    ...(overrides.errored as Record<string, unknown> | undefined),
  };
  const res = await api.queueCleaner.updateConfig({
    ...current,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ignoredDownloads: [],
    processNoContentId: false,
    downloadingMetadataMaxStrikes: 0,
    ...overrides,
    failedImport,
    errored,
  });
  if (!res.ok) {
    throw new Error(`queue cleaner config update failed: ${res.status} ${await res.text()}`);
  }
}

export interface QueueCheckSetupOptions {
  clientName: string;
  /** Defaults to a mock qBittorrent pointing at wiremock-dlc. */
  client?: DownloadClientPayload;
  /** Defaults to one Sonarr instance pointing at wiremock-arr. */
  instances?: QueueCheckInstance[];
}

/** Clears clients, instances and rules, then creates the client and arr instances a spec runs against. */
export async function setupQueueCheckEnvironment(api: CleanuparrApi, options: QueueCheckSetupOptions): Promise<void> {
  await deleteAllDownloadClients(api);
  await deleteAllInstances(api, 'sonarr');
  await deleteAllInstances(api, 'radarr');
  await deleteAllQueueRules(api, 'slow');
  await deleteAllQueueRules(api, 'stall');

  const clientPayload = options.client ?? buildDownloadClientPayload('qbittorrent', {
    name: options.clientName,
    host: TEST_CONFIG.mocks.downloadClientUrl,
  });
  const client = await api.downloadClient.create(clientPayload);
  expect(client.status, await client.text()).toBeLessThan(300);

  const instances = options.instances ?? [{
    type: 'sonarr' as const,
    name: `sonarr-${options.clientName}`,
    url: TEST_CONFIG.mocks.arrUrl,
  }];
  for (const instance of instances) {
    const created = await api.arr.createInstance(instance.type, {
      name: instance.name,
      url: instance.url,
      apiKey: 'k',
      version: 4,
      enabled: true,
    });
    expect(created.status, await created.text()).toBeLessThan(300);
  }
}

export async function cleanupQueueCheckEnvironment(api: CleanuparrApi): Promise<void> {
  await deleteAllInstances(api, 'sonarr');
  await deleteAllInstances(api, 'radarr');
  await deleteAllDownloadClients(api);
}
