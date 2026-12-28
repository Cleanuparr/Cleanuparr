import { createServer, type Server } from 'node:http';
import type { AddressInfo } from 'node:net';
import { CleanuparrApi } from '../helpers/api';
import type { ArrType } from '../helpers/api/arr';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import {
  cleanupQueueCheckEnvironment,
  setupQueueCheckEnvironment,
  stubQbitMock,
  uniqueHash,
  waitForEventCount,
} from '../helpers/queue-check';
import { farFutureCron, test, expect, TEST_CONFIG } from '../fixtures/base';

const ALL_ARR_TYPES: ArrType[] = ['sonarr', 'radarr', 'lidarr', 'readarr', 'whisparr', 'sportarr', 'chaptarr'];
const HEALTHY_QUEUE_PATH = '/healthy/api/v3/queue';

let baselineQc: Record<string, unknown>;
let baselineGeneral: Record<string, unknown>;
let token: string;
let stalledArr: Server | undefined;
let stalledRequests = 0;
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
    name: `stalled-arr-slow-${Date.now()}-${ruleIds.length}`,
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

function queueBody(id: number, hash: string, title: string): string {
  return JSON.stringify({
    page: 1,
    pageSize: 50,
    totalRecords: 1,
    records: [{
      id,
      title,
      downloadId: hash,
      protocol: 'torrent',
      status: 'downloading',
      trackedDownloadStatus: 'ok',
      trackedDownloadState: 'downloading',
      seriesId: 41,
      episodeId: 411,
    }],
  });
}

// WireMock sends no headers before its first delay, so it cannot stall in the middle of a body.
async function startStalledArr(body: string): Promise<string> {
  const server = createServer((_request, response) => {
    stalledRequests += 1;
    response.writeHead(200, { 'Content-Type': 'application/json' });
    response.write(body.slice(0, body.length / 2));
  });
  stalledArr = server;
  await new Promise<void>((resolve) => server.listen(0, resolve));
  return `http://localhost:${(server.address() as AddressInfo).port}`;
}

test.describe.serial('Queue Cleaner: stalled arr response', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();
    baselineGeneral = await admin.general.getJsonConfig();
    await deleteAllArrInstances();
    await setupQueueCheckEnvironment(admin, { clientName: `qbit-stalled-arr-${Date.now()}`, instances: [] });
    await setQueueCleaner();
  });

  test.afterEach(async () => {
    stalledArr?.closeAllConnections();
    stalledArr?.close();
    stalledArr = undefined;
    await admin.general.updateConfig(baselineGeneral);
    await admin.queueCleaner.updateConfig(baselineQc);
    for (const id of ruleIds.splice(0)) {
      await admin.queueCleaner.deleteRule('slow', id);
    }
    await deleteAllArrInstances();
  });

  test.afterAll(async () => {
    await admin.general.updateConfig(baselineGeneral).catch(() => undefined);
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await deleteAllArrInstances().catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
  });

  test('a stalled reply times out and the healthy instance still runs', async ({ mocks }) => {
    test.setTimeout(90_000);

    const stalledHash = uniqueHash();
    const healthyHash = uniqueHash();
    const stalledId = 3711;
    const healthyId = 3712;

    await stubQbitMock(mocks.downloadClient, [
      slowTorrent(stalledHash, 'stalled-slow'),
      slowTorrent(healthyHash, 'healthy-slow'),
    ]);
    await createSlowRule();
    await admin.general.patch({ httpTimeout: 1 });

    const stalledUrl = await startStalledArr(queueBody(stalledId, stalledHash, 'stalled-slow'));
    for (const [name, url] of [['stalled', stalledUrl], ['healthy', `${TEST_CONFIG.mocks.arrUrl}/healthy`]]) {
      const create = await admin.arr.createInstance('sonarr', {
        name,
        url,
        apiKey: 'k',
        version: 3,
        enabled: true,
      });
      expect(create.status, await create.text()).toBeLessThan(300);
    }

    await mocks.arr.stubMany([
      {
        request: { method: 'GET', urlPath: HEALTHY_QUEUE_PATH },
        response: {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
          body: queueBody(healthyId, healthyHash, 'healthy-slow'),
        },
        priority: 1,
      },
    ]);

    const firstRun = Date.now();
    await runJob(token, 'QueueCleaner', 20_000);
    expect(Date.now() - firstRun, 'the run waited for the stalled reply').toBeLessThan(15_000);
    expect(stalledRequests, 'the stalled instance was never asked').toBeGreaterThan(0);

    await waitForEventCount(admin, 'SlowSpeedStrike', healthyHash, 1);

    await expect
      .poll(async () => (await mocks.arr.findRequests({
        method: 'GET',
        urlPath: HEALTHY_QUEUE_PATH,
      })).length)
      .toBe(1);

    await runJob(token, 'QueueCleaner', 20_000);

    await expect
      .poll(async () => (await mocks.arr.findRequests({
        method: 'GET',
        urlPath: HEALTHY_QUEUE_PATH,
      })).length, {
        message: 'the next run did not process the healthy instance',
        timeout: 30_000,
      })
      .toBe(2);
    await waitForEventCount(admin, 'SlowSpeedStrike', healthyHash, 2);
  });
});
