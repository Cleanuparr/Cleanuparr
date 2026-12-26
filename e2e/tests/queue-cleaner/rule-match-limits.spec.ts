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

async function createSlowRule(overrides: Record<string, unknown>): Promise<void> {
  const res = await admin.queueCleaner.createRule('slow', {
    name: `slow-range-${Date.now()}-${ruleIds.length}`,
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
  ruleIds.push((JSON.parse(body) as { id: string }).id);
}

function slowTorrent(hash: string, name: string, progress: number) {
  return {
    hash,
    name,
    progress,
    downloadSpeed: 1024,
    size: 100 * 1024,
    downloaded: 50 * 1024,
  };
}

test.describe.serial('Queue Cleaner rule matching limits', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();

    await setupQueueCheckEnvironment(admin, { clientName: `qbit-range-${Date.now()}` });
    await setQueueCleaner();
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

  test('strikes only downloads within the rule completion range', async ({ api, mocks }) => {
    const below = uniqueHash();
    const inside = uniqueHash();
    const above = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      slowTorrent(below, 'below-range', 0.1),
      slowTorrent(above, 'above-range', 0.9),
      slowTorrent(inside, 'inside-range', 0.5),
    ]);
    await stubArrQueue(mocks, [
      { id: 3001, title: 'below-range', downloadId: below, seriesId: 3, episodeId: 31 },
      { id: 3002, title: 'above-range', downloadId: above, seriesId: 3, episodeId: 32 },
      { id: 3003, title: 'inside-range', downloadId: inside, seriesId: 3, episodeId: 33 },
    ]);
    await setQueueCleaner();
    await createSlowRule({ minCompletionPercentage: 20, maxCompletionPercentage: 80 });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'SlowSpeedStrike', inside, 3);

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 3003), {
        message: 'the in-range download was never removed at the strike limit',
        timeout: 30_000,
      })
      .toBe(true);

    expect(await eventsFor(api, 'SlowSpeedStrike', below), 'a download above the minimum must be left alone')
      .toHaveLength(0);
    expect(await eventsFor(api, 'SlowSpeedStrike', above), 'a download below the maximum must be left alone')
      .toHaveLength(0);
    const deletes = await queueDeletes(mocks.arr);
    expect(deletes.some((call) => call.id === 3001)).toBe(false);
    expect(deletes.some((call) => call.id === 3002)).toBe(false);
  });

  test('a disabled rule strikes nothing', async ({ api, mocks }) => {
    const disabledTarget = uniqueHash();
    const control = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      slowTorrent(disabledTarget, 'disabled-rule-target', 0.25),
      slowTorrent(control, 'enabled-rule-control', 0.75),
    ]);
    await stubArrQueue(mocks, [
      { id: 3011, title: 'disabled-rule-target', downloadId: disabledTarget, seriesId: 4, episodeId: 41 },
      { id: 3012, title: 'enabled-rule-control', downloadId: control, seriesId: 4, episodeId: 42 },
    ]);
    await setQueueCleaner();
    await createSlowRule({
      enabled: false,
      minCompletionPercentage: 0,
      maxCompletionPercentage: 50,
    });
    await createSlowRule({
      enabled: true,
      minCompletionPercentage: 50,
      maxCompletionPercentage: 100,
    });

    await runJob(token, 'QueueCleaner');
    await waitForEventCount(api, 'SlowSpeedStrike', control, 1);

    expect(await eventsFor(api, 'SlowSpeedStrike', disabledTarget), 'a disabled rule must not strike')
      .toHaveLength(0);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 3011)).toBe(false);
  });
});
