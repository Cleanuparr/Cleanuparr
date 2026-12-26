import { CleanuparrApi } from '../helpers/api';
import type { ArrType } from '../helpers/api/arr';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import {
  cleanupQueueCheckEnvironment,
  eventsFor,
  setupQueueCheckEnvironment,
  stubQbitMock,
  uniqueHash,
  waitForEventCount,
} from '../helpers/queue-check';
import { farFutureCron, test, expect, TEST_CONFIG } from '../fixtures/base';

const ALL_ARR_TYPES: ArrType[] = ['sonarr', 'radarr', 'lidarr', 'readarr', 'whisparr', 'sportarr', 'chaptarr'];

let baselineQc: Record<string, unknown>;
let token: string;
let admin: CleanuparrApi;
const ruleIds: string[] = [];

async function deleteAllArrInstances(): Promise<void> {
  for (const type of ALL_ARR_TYPES) {
    const config = (await (await admin.arr.getConfig(type)).json()) as { instances?: Array<{ id: string }> };
    for (const instance of config.instances ?? []) {
      await admin.arr.deleteInstance(type, instance.id);
    }
  }
}

async function setQueueCleaner(): Promise<void> {
  const res = await admin.queueCleaner.updateConfig({
    ...baselineQc,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ignoredDownloads: [],
    failedImport: { ...(baselineQc.failedImport as Record<string, unknown>), maxStrikes: 0 },
  });
  expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
}

async function createSlowRule(): Promise<void> {
  const res = await admin.queueCleaner.createRule('slow', {
    name: `arr-instances-slow-${Date.now()}-${ruleIds.length}`,
    enabled: true,
    maxStrikes: 3,
    privacyType: 'Both',
    contentType: 'All',
    minCompletionPercentage: 0,
    maxCompletionPercentage: 100,
    deletePrivateTorrentsFromClient: false,
    changeCategory: false,
    resetStrikesOnProgress: false,
    minSpeed: '100KB',
    maxTimeHours: 0,
    ignoreAboveSize: null,
    ignoreWhileAltSpeedActive: false,
  });
  const body = await res.text();
  expect(res.status, body).toBeLessThan(300);
  ruleIds.push((JSON.parse(body) as { id: string }).id);
}

function slowTorrent(hash: string, name: string) {
  return {
    hash,
    name,
    progress: 0.5,
    downloadSpeed: 1024,
    size: 100_000,
    downloaded: 50_000,
  };
}

function queueStub(prefix: string, api: 'v1' | 'v3', record: Record<string, unknown>) {
  return {
    request: { method: 'GET' as const, urlPath: `/${prefix}/api/${api}/queue` },
    response: {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ page: 1, pageSize: 50, totalRecords: 1, records: [record] }),
    },
  };
}

function deleteStub(prefix: string, api: 'v1' | 'v3') {
  return {
    request: { method: 'DELETE' as const, urlPathPattern: `/${prefix}/api/${api}/queue/.*` },
    response: { status: 200, jsonBody: {} },
  };
}

test.describe.serial('Queue Cleaner across arr types and instances', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();
    await deleteAllArrInstances();
    await setupQueueCheckEnvironment(admin, { clientName: `qbit-arr-instances-${Date.now()}`, instances: [] });
    await setQueueCleaner();
  });

  test.afterEach(async () => {
    await admin.queueCleaner.updateConfig(baselineQc);
    for (const id of ruleIds.splice(0)) {
      await admin.queueCleaner.deleteRule('slow', id);
    }
    await deleteAllArrInstances();
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await deleteAllArrInstances().catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
  });

  test('processes Lidarr, Readarr, Chaptarr, Whisparr and Sportarr in one run', async ({ mocks }) => {
    const cases = [
      { type: 'lidarr' as ArrType, version: 1, api: 'v1' as const, ids: { artistId: 11, albumId: 111 } },
      { type: 'readarr' as ArrType, version: 1, api: 'v1' as const, ids: { authorId: 12, bookId: 112 } },
      { type: 'chaptarr' as ArrType, version: 1, api: 'v1' as const, ids: { authorId: 13, bookId: 113 } },
      { type: 'whisparr' as ArrType, version: 3, api: 'v3' as const, ids: { movieId: 14 } },
      { type: 'sportarr' as ArrType, version: 3, api: 'v3' as const, ids: { seriesId: 15, episodeId: 115 } },
    ];
    const torrents = cases.map((item, index) => ({
      hash: uniqueHash(),
      name: `arr-type-${item.type}`,
      id: 3601 + index,
    }));

    await stubQbitMock(mocks.downloadClient, torrents.map((item) => slowTorrent(item.hash, item.name)));
    await createSlowRule();

    for (const [index, item] of cases.entries()) {
      const torrent = torrents[index];
      const prefix = `${item.type}-case`;
      const create = await admin.arr.createInstance(item.type, {
        name: `queue-${item.type}`,
        url: `${TEST_CONFIG.mocks.arrUrl}/${prefix}`,
        apiKey: 'k',
        version: item.version,
        enabled: true,
      });
      expect(create.status, await create.text()).toBeLessThan(300);

      await mocks.arr.stubMany([
        queueStub(prefix, item.api, {
          id: torrent.id,
          title: torrent.name,
          downloadId: torrent.hash,
          protocol: 'torrent',
          status: 'downloading',
          trackedDownloadStatus: 'ok',
          trackedDownloadState: 'downloading',
          ...item.ids,
        }),
        deleteStub(prefix, item.api),
      ]);
    }

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }

    for (const [index, item] of cases.entries()) {
      const torrent = torrents[index];
      const prefix = `${item.type}-case`;
      await waitForEventCount(admin, 'SlowSpeedStrike', torrent.hash, 3);
      await expect
        .poll(async () => (await mocks.arr.findRequests({
          method: 'DELETE',
          urlPattern: `/${prefix}/api/${item.api}/queue/${torrent.id}.*`,
        })).length, {
          message: `${item.type} queue item was never removed`,
          timeout: 30_000,
        })
        .toBeGreaterThan(0);
    }
  });

  test('processes healthy instances when an unreachable instance is enabled', async ({ mocks }) => {
    const hashes = [uniqueHash(), uniqueHash()];
    const names = ['instance-a-slow', 'instance-b-slow'];
    await stubQbitMock(mocks.downloadClient, hashes.map((hash, index) => slowTorrent(hash, names[index])));
    await createSlowRule();

    const unreachable = await admin.arr.createInstance('sonarr', {
      name: 'unreachable-instance',
      url: 'http://127.0.0.1:1',
      apiKey: 'k',
      version: 3,
      enabled: true,
    });
    expect(unreachable.status, await unreachable.text()).toBeLessThan(300);

    for (const [index, prefix] of ['healthy-a', 'healthy-b'].entries()) {
      const create = await admin.arr.createInstance('sonarr', {
        name: prefix,
        url: `${TEST_CONFIG.mocks.arrUrl}/${prefix}`,
        apiKey: 'k',
        version: 3,
        enabled: true,
      });
      expect(create.status, await create.text()).toBeLessThan(300);
      await mocks.arr.stubMany([
        queueStub(prefix, 'v3', {
          id: 3611 + index,
          title: names[index],
          downloadId: hashes[index],
          protocol: 'torrent',
          status: 'downloading',
          trackedDownloadStatus: 'ok',
          trackedDownloadState: 'downloading',
          seriesId: 21,
          episodeId: 211 + index,
        }),
        deleteStub(prefix, 'v3'),
      ]);
    }

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }

    for (const [index, prefix] of ['healthy-a', 'healthy-b'].entries()) {
      await waitForEventCount(admin, 'SlowSpeedStrike', hashes[index], 3);
      await expect
        .poll(async () => (await mocks.arr.findRequests({
          method: 'DELETE',
          urlPattern: `/${prefix}/api/v3/queue/${3611 + index}.*`,
        })).length, {
          message: `${prefix} was never processed`,
          timeout: 30_000,
        })
        .toBeGreaterThan(0);
    }
  });

  test('suppresses a duplicate removal while the first removal is in flight', async ({ api, mocks }) => {
    const hash = uniqueHash();
    const prefix = 'dedupe';
    const recordId = 3621;

    await stubQbitMock(mocks.downloadClient, [slowTorrent(hash, 'dedupe-slow')]);
    await createSlowRule();

    for (const [index, name] of ['dedupe-a', 'dedupe-b'].entries()) {
      const create = await api.arr.createInstance('sonarr', {
        name: `${name}-${index}`,
        url: `${TEST_CONFIG.mocks.arrUrl}/${prefix}`,
        apiKey: 'k',
        version: 3,
        enabled: true,
      });
      expect(create.status, await create.text()).toBeLessThan(300);
    }

    await mocks.arr.stubMany([
      queueStub(prefix, 'v3', {
        id: recordId,
        title: 'dedupe-slow',
        downloadId: hash,
        protocol: 'torrent',
        status: 'downloading',
        trackedDownloadStatus: 'ok',
        trackedDownloadState: 'downloading',
        seriesId: 31,
        episodeId: 311,
      }),
      {
        request: { method: 'DELETE', urlPath: `/${prefix}/api/v3/queue/${recordId}` },
        response: { status: 200, jsonBody: {}, fixedDelayMilliseconds: 3_000 },
      },
    ]);

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }

    await expect
      .poll(async () => (await mocks.arr.findRequests({
        method: 'DELETE',
        urlPattern: `/${prefix}/api/v3/queue/${recordId}.*`,
      })).length, {
        message: 'the delayed removal never ran',
        timeout: 30_000,
      })
      .toBe(1);

    expect((await eventsFor(admin, 'DownloadMarkedForDeletion', hash)).length, 'only one removal should be marked')
      .toBe(1);
  });
});
