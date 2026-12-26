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
    name: `stall-min-progress-${Date.now()}-${ruleIds.length}`,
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

test.describe.serial('Queue Cleaner stall minimum progress', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();

    await setupQueueCheckEnvironment(admin, { clientName: `qbit-stall-min-${Date.now()}` });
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

  test('progress below minimumProgress keeps strikes while enough progress resets them', async ({ api, mocks }) => {
    const lowHash = uniqueHash();
    const highHash = uniqueHash();

    const torrents = (lowDownloaded: number, highDownloaded: number) => [
      { hash: lowHash, name: 'stall-min-low', state: 'stalledDL', progress: 0.02, size: 100_000, downloaded: lowDownloaded },
      { hash: highHash, name: 'stall-min-high', state: 'stalledDL', progress: 0.05, size: 100_000, downloaded: highDownloaded },
    ];

    await stubQbitMock(mocks.downloadClient, torrents(1000, 1000));
    await stubArrQueue(mocks, [
      { id: 2201, title: 'stall-min-low', downloadId: lowHash, seriesId: 2, episodeId: 31 },
      { id: 2202, title: 'stall-min-high', downloadId: highHash, seriesId: 2, episodeId: 32 },
    ]);
    await createStallRule({ minimumProgress: '1KB' });

    await runJob(token, 'QueueCleaner');
    await waitForEventCount(api, 'StalledStrike', lowHash, 1);
    await waitForEventCount(api, 'StalledStrike', highHash, 1);

    await stubQbitMock(mocks.downloadClient, torrents(1500, 6000), 1);
    await runJob(token, 'QueueCleaner');

    await expect
      .poll(async () => (await eventsFor(api, 'StrikeReset', highHash)).length, {
        message: 'progress above the threshold should reset strikes',
        timeout: 30_000,
      })
      .toBe(1);
    expect(await eventsFor(api, 'StrikeReset', lowHash), 'progress below the threshold must not reset strikes')
      .toHaveLength(0);

    const lowStrikes = await eventsFor(api, 'StalledStrike', lowHash);
    const highStrikes = await eventsFor(api, 'StalledStrike', highHash);
    expect(lowStrikes.map((event) => event.strikeCount).sort()).toEqual([1, 2]);
    expect(highStrikes.map((event) => event.strikeCount).sort()).toEqual([1, 1]);
  });
});
