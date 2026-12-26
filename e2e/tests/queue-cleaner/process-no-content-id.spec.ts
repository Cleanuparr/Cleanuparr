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

async function setQueueCleaner(processNoContentId: boolean): Promise<void> {
  const res = await admin.queueCleaner.updateConfig({
    ...baselineQc,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ignoredDownloads: [],
    processNoContentId,
    failedImport: { ...(baselineQc.failedImport as Record<string, unknown>), maxStrikes: 0 },
  });
  expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
}

async function createSlowRule(): Promise<void> {
  const res = await admin.queueCleaner.createRule('slow', {
    name: `slow-content-id-${Date.now()}-${ruleIds.length}`,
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
  return { hash, name, progress: 0.5, downloadSpeed: 1024, size: 100 * 1024, downloaded: 50 * 1024 };
}

test.describe.serial('Queue Cleaner processNoContentId', () => {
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
        name: `qbit-content-id-${Date.now()}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
      }),
    );
    expect(client.status, await client.text()).toBeLessThan(300);

    const instance = await admin.arr.createInstance('sonarr', {
      name: `sonarr-content-id-${Date.now()}`,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'k',
      version: 4,
      enabled: true,
    });
    expect(instance.status, await instance.text()).toBeLessThan(300);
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

  test('off: skips a queue record without a content id while removing its control', async ({ api, mocks }) => {
    const noContent = uniqueHash();
    const control = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      slowTorrent(noContent, 'no-content-slow'),
      slowTorrent(control, 'control-slow'),
    ]);
    await stubArrQueue(mocks, [
      { id: 6001, title: 'no-content-slow', downloadId: noContent },
      { id: 6002, title: 'control-slow', downloadId: control, seriesId: 7, episodeId: 71 },
    ]);
    await setQueueCleaner(false);
    await createSlowRule();

    for (let run = 1; run <= 3; run++) {
      expect((await api.jobs.trigger('QueueCleaner')).status).toBeLessThan(300);

      await waitForEventCount(api, 'SlowSpeedStrike', control, run);

      expect(await eventsFor(api, 'SlowSpeedStrike', noContent), 'a record without a content id must be skipped')
        .toHaveLength(0);
    }

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 6002), {
        message: 'the control download was never removed at the strike limit',
        timeout: 30_000,
      })
      .toBe(true);

    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 6001)).toBe(false);
  });

  test('on: processes a queue record without a content id', async ({ api, mocks }) => {
    const noContent = uniqueHash();
    const control = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      slowTorrent(noContent, 'no-content-processed'),
      slowTorrent(control, 'control-processed'),
    ]);
    await stubArrQueue(mocks, [
      { id: 6011, title: 'no-content-processed', downloadId: noContent },
      { id: 6012, title: 'control-processed', downloadId: control, seriesId: 8, episodeId: 81 },
    ]);
    await setQueueCleaner(true);
    await createSlowRule();

    for (let run = 1; run <= 3; run++) {
      expect((await api.jobs.trigger('QueueCleaner')).status).toBeLessThan(300);

      await waitForEventCount(api, 'SlowSpeedStrike', control, run);
      await waitForEventCount(api, 'SlowSpeedStrike', noContent, run);
    }

    await expect
      .poll(async () => {
        const deletes = await queueDeletes(mocks.arr);
        return deletes.some((call) => call.id === 6011) && deletes.some((call) => call.id === 6012);
      }, {
        message: 'both downloads should be removed at the strike limit',
        timeout: 30_000,
      })
      .toBe(true);
  });
});
