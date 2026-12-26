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
let baselineGeneral: Record<string, unknown>;
let admin: CleanuparrApi;
const ruleIds: string[] = [];

async function setQueueCleaner(ignoredDownloads: string[]): Promise<void> {
  const res = await admin.queueCleaner.updateConfig({
    ...baselineQc,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ignoredDownloads,
    failedImport: { ...(baselineQc.failedImport as Record<string, unknown>), maxStrikes: 0 },
  });
  expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
}

async function setGeneral(ignoredDownloads: string[]): Promise<void> {
  const res = await admin.general.updateConfig({ ...baselineGeneral, ignoredDownloads });
  expect(res.ok, `general config update: ${res.status} ${await res.text()}`).toBe(true);
}

async function createSlowRule(): Promise<void> {
  const res = await admin.queueCleaner.createRule('slow', {
    name: `slow-ignored-${Date.now()}-${ruleIds.length}`,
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

test.describe.serial('Queue Cleaner ignored downloads', () => {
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
        name: `qbit-ignored-${Date.now()}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
      }),
    );
    expect(client.status, await client.text()).toBeLessThan(300);

    const instance = await admin.arr.createInstance('sonarr', {
      name: `sonarr-ignored-${Date.now()}`,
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

  for (const source of ['queue-cleaner', 'general'] as const) {
    test(`skips a hash from the ${source} ignored downloads list`, async ({ api, mocks }) => {
      const control = uniqueHash();
      const ignored = uniqueHash();

      await stubQbitMock(mocks.downloadClient, [
        { hash: ignored, name: 'ignored-slow', progress: 0.5, downloadSpeed: 1024, size: 100 * 1024, downloaded: 50 * 1024 },
        { hash: control, name: 'control-slow', progress: 0.5, downloadSpeed: 1024, size: 100 * 1024, downloaded: 50 * 1024 },
      ]);
      await stubArrQueue(mocks, [
        { id: 5001, title: 'ignored-slow', downloadId: ignored, seriesId: 6, episodeId: 61 },
        { id: 5002, title: 'control-slow', downloadId: control, seriesId: 6, episodeId: 62 },
      ]);

      await setGeneral(source === 'general' ? [ignored] : []);
      await setQueueCleaner(source === 'queue-cleaner' ? [ignored] : []);
      await createSlowRule();

      for (let run = 1; run <= 3; run++) {
        expect((await api.jobs.trigger('QueueCleaner')).status).toBeLessThan(300);

        await waitForEventCount(api, 'SlowSpeedStrike', control, run);

        expect(await eventsFor(api, 'SlowSpeedStrike', ignored), 'the ignored download must not be struck')
          .toHaveLength(0);
      }

      await expect
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 5002), {
          message: 'the control download was never removed at the strike limit',
          timeout: 30_000,
        })
        .toBe(true);

      expect((await queueDeletes(mocks.arr)).some((call) => call.id === 5001)).toBe(false);
    });
  }
});
