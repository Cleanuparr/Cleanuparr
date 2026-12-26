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
import { farFutureCron, test, expect, TEST_CONFIG } from '../fixtures/base';

let baselineQc: Record<string, unknown>;
let admin: CleanuparrApi;
const ruleIds: string[] = [];

async function setQueueCleaner(config: Record<string, unknown>): Promise<void> {
  const res = await admin.queueCleaner.updateConfig({
    ...baselineQc,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ...config,
  });
  expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
}

async function createSlowRule(overrides: Record<string, unknown>): Promise<string> {
  const res = await admin.queueCleaner.createRule('slow', {
    name: `slow-rule-${Date.now()}-${ruleIds.length}`,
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
    ...overrides,
  });
  const body = await res.text();
  expect(res.status, body).toBeLessThan(300);
  const created = JSON.parse(body) as { id: string };
  ruleIds.push(created.id);
  return created.id;
}

test.describe.serial('Queue Cleaner slow rule', () => {
  test.beforeAll(async () => {
    admin = new CleanuparrApi({ token: await loginAndGetToken() });
    baselineQc = await admin.queueCleaner.getJsonConfig();

    await deleteAllDownloadClients(admin);
    await deleteAllInstances(admin, 'sonarr');
    await deleteAllInstances(admin, 'radarr');
    await deleteAllQueueRules(admin, 'slow');
    await deleteAllQueueRules(admin, 'stall');

    const client = await admin.downloadClient.create(
      buildDownloadClientPayload('qbittorrent', {
        name: `qbit-slow-${Date.now()}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
      }),
    );
    expect(client.status, await client.text()).toBeLessThan(300);

    const instance = await admin.arr.createInstance('sonarr', {
      name: `sonarr-slow-${Date.now()}`,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'k',
      version: 4,
      enabled: true,
    });
    expect(instance.status, await instance.text()).toBeLessThan(300);

    await setQueueCleaner({
      failedImport: { ...(baselineQc.failedImport as Record<string, unknown>), maxStrikes: 0 },
    });
  });

  test.afterEach(async () => {
    await admin.queueCleaner.updateConfig(baselineQc);
    for (const id of ruleIds.splice(0)) {
      await admin.queueCleaner.deleteRule('slow', id);
    }
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await deleteAllInstances(admin, 'sonarr');
    await deleteAllDownloadClients(admin);
  });

  test('strikes a low-speed download, removes it at the limit, and leaves a large one alone', async ({ api, mocks }) => {
    const small = uniqueHash();
    const large = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      {
        hash: large,
        name: 'slow-large',
        progress: 0.5,
        downloadSpeed: 1024,
        size: 2 * 1024 * 1024,
        downloaded: 1024 * 1024,
      },
      {
        hash: small,
        name: 'slow-small',
        progress: 0.5,
        downloadSpeed: 1024,
        size: 100 * 1024,
        downloaded: 50 * 1024,
      },
    ]);
    await stubArrQueue(mocks, [
      { id: 1001, title: 'slow-large', downloadId: large, seriesId: 1, episodeId: 11 },
      { id: 1002, title: 'slow-small', downloadId: small, seriesId: 1, episodeId: 12 },
    ]);
    await setQueueCleaner({ ignoredDownloads: [] });
    await createSlowRule({ ignoreAboveSize: '1MB' });

    for (let run = 1; run <= 3; run++) {
      expect((await api.jobs.trigger('QueueCleaner')).status).toBeLessThan(300);

      await waitForEventCount(api, 'SlowSpeedStrike', small, run);

      expect(await eventsFor(api, 'SlowSpeedStrike', large), 'a torrent above ignoreAboveSize must not be struck')
        .toHaveLength(0);
    }

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 1002), {
        message: 'the slow download was never removed at the strike limit',
        timeout: 30_000,
      })
      .toBe(true);

    const deletes = await queueDeletes(mocks.arr);
    const removed = deletes.find((call) => call.id === 1002);
    expect(removed?.removeFromClient).toBe(true);
    expect(removed?.blocklist).toBe(true);
    expect(deletes.some((call) => call.id === 1001)).toBe(false);
  });
});
