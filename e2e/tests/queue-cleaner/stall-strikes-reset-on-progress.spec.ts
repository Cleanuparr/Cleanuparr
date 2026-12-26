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

async function createStallRule(overrides: Record<string, unknown>): Promise<void> {
  const res = await admin.queueCleaner.createRule('stall', {
    name: `stall-reset-${Date.now()}-${ruleIds.length}`,
    enabled: true,
    maxStrikes: 3,
    privacyType: 'Both',
    contentType: 'All',
    minCompletionPercentage: 0,
    maxCompletionPercentage: 100,
    deletePrivateTorrentsFromClient: false,
    changeCategory: false,
    resetStrikesOnProgress: true,
    minimumProgress: null,
    ...overrides,
  });
  const body = await res.text();
  expect(res.status, body).toBeLessThan(300);
  ruleIds.push((JSON.parse(body) as { id: string }).id);
}

test.describe.serial('Queue Cleaner stall strikes reset on progress', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();

    await setupQueueCheckEnvironment(admin, { clientName: `qbit-stall-reset-${Date.now()}` });
    await setQueueCleaner();
  });

  test.afterEach(async () => {
    await admin.queueCleaner.updateConfig(baselineQc);
    for (const id of ruleIds.splice(0)) {
      await admin.queueCleaner.deleteRule('stall', id);
    }
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
  });

  test('progress resets strikes with the toggle on and leaves them with the toggle off', async ({ api, mocks }) => {
    const resetHash = uniqueHash();
    const keepHash = uniqueHash();

    const torrents = (downloaded: number) => [
      {
        hash: keepHash,
        name: 'stall-keep',
        state: 'stalledDL',
        progress: 0.75,
        size: 100_000,
        downloaded,
      },
      {
        hash: resetHash,
        name: 'stall-reset',
        state: 'stalledDL',
        progress: 0.25,
        size: 100_000,
        downloaded,
      },
    ];

    await stubQbitMock(mocks.downloadClient, torrents(1000));
    await stubArrQueue(mocks, [
      { id: 2001, title: 'stall-keep', downloadId: keepHash, seriesId: 2, episodeId: 21 },
      { id: 2002, title: 'stall-reset', downloadId: resetHash, seriesId: 2, episodeId: 22 },
    ]);
    await setQueueCleaner();
    await createStallRule({
      minCompletionPercentage: 0,
      maxCompletionPercentage: 50,
      resetStrikesOnProgress: true,
    });
    await createStallRule({
      minCompletionPercentage: 50,
      maxCompletionPercentage: 100,
      resetStrikesOnProgress: false,
    });

    await runJob(token, 'QueueCleaner');
    await waitForEventCount(api, 'StalledStrike', resetHash, 1);
    await waitForEventCount(api, 'StalledStrike', keepHash, 1);

    await stubQbitMock(mocks.downloadClient, torrents(2000), 1);
    await runJob(token, 'QueueCleaner');

    await waitForEventCount(api, 'StrikeReset', resetHash, 1);
    await waitForEventCount(api, 'StalledStrike', keepHash, 2);

    const resetStrikes = await eventsFor(api, 'StalledStrike', resetHash);
    expect(resetStrikes).toHaveLength(2);
    expect(resetStrikes.every((event) => event.strikeCount === 1)).toBe(true);
    const keepStrikes = await eventsFor(api, 'StalledStrike', keepHash);
    expect(keepStrikes).toHaveLength(2);
    expect(Math.max(...keepStrikes.map((event) => event.strikeCount ?? 0))).toBe(2);
    expect(await eventsFor(api, 'StrikeReset', keepHash), 'progress must not reset strikes with the toggle off')
      .toHaveLength(0);
  });
});
