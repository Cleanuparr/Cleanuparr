import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import {
  cleanupQueueCheckEnvironment,
  eventsFor,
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
    name: `slow-reset-${Date.now()}-${ruleIds.length}`,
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

test.describe.serial('Queue Cleaner slow strikes reset on progress', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();
    await setupQueueCheckEnvironment(admin, { clientName: `qbit-slow-reset-${Date.now()}` });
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

  test('resets slow strikes only when the matched rule enables the reset', async ({ mocks }) => {
    const resetHash = uniqueHash();
    const keepHash = uniqueHash();

    const torrents = (downloadSpeed: number) => [
      {
        hash: resetHash,
        name: 'slow-reset-target',
        progress: 0.25,
        downloadSpeed,
        size: 100_000,
        downloaded: 25_000,
      },
      {
        hash: keepHash,
        name: 'slow-reset-keep',
        progress: 0.75,
        downloadSpeed,
        size: 100_000,
        downloaded: 75_000,
      },
    ];

    await stubQbitMock(mocks.downloadClient, torrents(1024));
    await stubArrQueue(mocks, [
      { id: 2101, title: 'slow-reset-target', downloadId: resetHash, seriesId: 1, episodeId: 11 },
      { id: 2102, title: 'slow-reset-keep', downloadId: keepHash, seriesId: 1, episodeId: 12 },
    ]);
    await setQueueCleaner();
    await createSlowRule({ minCompletionPercentage: 0, maxCompletionPercentage: 50, resetStrikesOnProgress: true });
    await createSlowRule({ minCompletionPercentage: 50, maxCompletionPercentage: 100, resetStrikesOnProgress: false });

    await runJob(token, 'QueueCleaner');
    await waitForEventCount(admin, 'SlowSpeedStrike', resetHash, 1);
    await waitForEventCount(admin, 'SlowSpeedStrike', keepHash, 1);

    await stubQbitMock(mocks.downloadClient, torrents(2_000_000), 1);
    await runJob(token, 'QueueCleaner');

    await waitForEventCount(admin, 'StrikeReset', resetHash, 1);
    expect(await eventsFor(admin, 'StrikeReset', keepHash), 'a rule without the reset flag must not reset strikes')
      .toHaveLength(0);
    expect(await eventsFor(admin, 'SlowSpeedStrike', resetHash)).toHaveLength(1);
    expect(await eventsFor(admin, 'SlowSpeedStrike', keepHash)).toHaveLength(1);
  });
});

