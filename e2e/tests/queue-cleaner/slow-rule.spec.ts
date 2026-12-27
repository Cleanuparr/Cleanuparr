import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import {
  cleanupQueueCheckEnvironment,
  eventsFor,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubArrQueue,
  stubQbitMock,
  uniqueHash,
  waitForEventCount,
} from '../helpers/queue-check';
import { farFutureCron, test, expect } from '../fixtures/base';

let baselineQc: Record<string, unknown>;
let token: string;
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
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();

    await setupQueueCheckEnvironment(admin, { clientName: `qbit-slow-${Date.now()}` });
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
    await cleanupQueueCheckEnvironment(admin);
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

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'SlowSpeedStrike', small, 3);

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 1002), {
        message: 'the slow download was never removed at the strike limit',
        timeout: 30_000,
      })
      .toBe(true);

    expect(await eventsFor(api, 'SlowSpeedStrike', large), 'a torrent above ignoreAboveSize must not be struck')
      .toHaveLength(0);
    const deletes = await queueDeletes(mocks.arr);
    const removed = deletes.find((call) => call.id === 1002);
    expect(removed?.removeFromClient).toBe(true);
    expect(removed?.blocklist).toBe(true);
    expect(deletes.some((call) => call.id === 1001)).toBe(false);
  });
});
