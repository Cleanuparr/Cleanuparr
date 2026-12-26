import { CleanuparrApi } from '../helpers/api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { loginAndGetToken } from '../helpers/app-api';
import {
  deleteAllDownloadClients,
  deleteAllInstances,
  deleteAllQueueRules,
  eventsFor,
  queueDeletes,
  stubArrQueue,
  stubQbitMock,
  uniqueHash,
  waitForEventCount,
} from '../helpers/queue-check';
import { appLogsSince } from '../helpers/test-lifecycle';
import { farFutureCron, test, expect, TEST_CONFIG } from '../fixtures/base';

let baselineQc: Record<string, unknown>;
let baselineGeneral: Record<string, unknown>;
let admin: CleanuparrApi;
const ruleIds: string[] = [];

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

async function setConnectivity(urls: string[]): Promise<void> {
  const res = await admin.general.updateConfig({
    ...baselineGeneral,
    connectivityCheckEnabled: urls.length > 0,
    connectivityCheckUrls: urls,
  });
  expect(res.ok, `general config update: ${res.status} ${await res.text()}`).toBe(true);
}

async function createSlowRule(): Promise<void> {
  const res = await admin.queueCleaner.createRule('slow', {
    name: `slow-connectivity-${Date.now()}-${ruleIds.length}`,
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

test.describe.serial('Queue Cleaner internet connectivity check', () => {
  test.beforeAll(async () => {
    admin = new CleanuparrApi({ token: await loginAndGetToken() });
    baselineQc = await admin.queueCleaner.getJsonConfig();
    baselineGeneral = await admin.general.getJsonConfig();

    await deleteAllDownloadClients(admin);
    await deleteAllInstances(admin, 'sonarr');
    await deleteAllInstances(admin, 'radarr');
    await deleteAllQueueRules(admin, 'slow');
    await deleteAllQueueRules(admin, 'stall');

    const client = await admin.downloadClient.create(
      buildDownloadClientPayload('qbittorrent', {
        name: `qbit-connectivity-${Date.now()}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
      }),
    );
    expect(client.status, await client.text()).toBeLessThan(300);

    const instance = await admin.arr.createInstance('sonarr', {
      name: `sonarr-connectivity-${Date.now()}`,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'k',
      version: 4,
      enabled: true,
    });
    expect(instance.status, await instance.text()).toBeLessThan(300);
  });

  test.afterEach(async () => {
    await admin.queueCleaner.updateConfig(baselineQc);
    await admin.general.updateConfig(baselineGeneral);
    for (const id of ruleIds.splice(0)) {
      await admin.queueCleaner.deleteRule('slow', id);
    }
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await admin.general.updateConfig(baselineGeneral).catch(() => undefined);
    await deleteAllInstances(admin, 'sonarr');
    await deleteAllDownloadClients(admin);
  });

  test('strikes and removes nothing when connectivity probes fail', async ({ api, mocks }) => {
    const hash = uniqueHash();
    const probeOk = `${TEST_CONFIG.mocks.downloadClientUrl}/probe-ok`;
    const probeFail = `${TEST_CONFIG.mocks.downloadClientUrl}/probe-fail`;

    await mocks.downloadClient.stub({
      request: { method: 'GET', urlPath: '/probe-ok' },
      response: { status: 200, body: 'ok' },
      priority: 1,
    });
    await mocks.downloadClient.stub({
      request: { method: 'GET', urlPath: '/probe-fail' },
      response: { status: 500, body: 'down' },
      priority: 1,
    });
    await stubQbitMock(mocks.downloadClient, [
      { hash, name: 'connectivity-control', progress: 0.5, downloadSpeed: 1024, size: 100 * 1024, downloaded: 50 * 1024 },
    ]);
    await stubArrQueue(mocks, [
      { id: 8001, title: 'connectivity-control', downloadId: hash, seriesId: 10, episodeId: 101 },
    ]);
    await setConnectivity([probeOk]);
    await setQueueCleaner();
    await createSlowRule();

    for (let run = 1; run <= 2; run++) {
      expect((await api.jobs.trigger('QueueCleaner')).status).toBeLessThan(300);
      await waitForEventCount(api, 'SlowSpeedStrike', hash, run);
    }
    expect(await queueDeletes(mocks.arr)).toHaveLength(0);

    await setConnectivity([probeFail]);

    const startedAt = new Date().toISOString();
    const queueGetsBefore = (await mocks.arr.findRequests({ method: 'GET', urlPath: '/api/v3/queue' })).length;
    expect((await api.jobs.trigger('QueueCleaner')).status).toBeLessThan(300);

    await expect
      .poll(async () => (await mocks.downloadClient.findRequests({ method: 'GET', urlPath: '/probe-fail' })).length, {
        message: 'the connectivity probe was never called',
        timeout: 30_000,
      })
      .toBeGreaterThan(0);

    await expect
      .poll(() => appLogsSince(startedAt), {
        message: 'the Queue Cleaner run never stopped at the connectivity check',
        timeout: 30_000,
      })
      .toContain('skip QueueCleaner run | no internet connectivity detected');

    const strikes = await eventsFor(api, 'SlowSpeedStrike', hash);
    expect(strikes).toHaveLength(2);
    expect(Math.max(...strikes.map((event) => event.strikeCount ?? 0))).toBe(2);
    expect(await queueDeletes(mocks.arr), 'the failing run must not remove the download').toHaveLength(0);
    const queueGetsAfter = (await mocks.arr.findRequests({ method: 'GET', urlPath: '/api/v3/queue' })).length;
    expect(queueGetsAfter, 'the failing run must not read the arr queue').toBe(queueGetsBefore);
  });
});
