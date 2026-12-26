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
    name: `slow-options-${Date.now()}-${ruleIds.length}`,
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

function slowTorrent(hash: string, name: string, overrides: Record<string, unknown> = {}) {
  return {
    hash,
    name,
    progress: 0.5,
    downloadSpeed: 1024,
    size: 100_000,
    downloaded: 50_000,
    ...overrides,
  };
}

test.describe.serial('Queue Cleaner slow rule behaviours', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();

    await setupQueueCheckEnvironment(admin, { clientName: `qbit-slow-options-${Date.now()}` });
    await setQueueCleaner();
  });

  test.afterEach(async () => {
    await admin.queueCleaner.updateConfig(baselineQc);
    await admin.general.patch({ dryRun: false }).catch(() => undefined);
    for (const id of ruleIds.splice(0)) {
      await admin.queueCleaner.deleteRule('slow', id);
    }
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await admin.general.patch({ dryRun: false }).catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
  });

  test('rule action flags recategorise or delete private downloads', async ({ api, mocks }) => {
    const deletePrivate = uniqueHash();
    const keepPrivate = uniqueHash();
    const changeHash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      slowTorrent(deletePrivate, 'rule-delete-private', { progress: 0.1, downloaded: 10_000, isPrivate: true }),
      slowTorrent(keepPrivate, 'rule-keep-private', { progress: 0.35, downloaded: 35_000, isPrivate: true }),
      slowTorrent(changeHash, 'rule-change-category', { progress: 0.7, downloaded: 70_000, isPrivate: true }),
    ]);
    await stubArrQueue(mocks, [
      { id: 3401, title: 'rule-delete-private', downloadId: deletePrivate, seriesId: 3, episodeId: 31 },
      { id: 3402, title: 'rule-keep-private', downloadId: keepPrivate, seriesId: 3, episodeId: 32 },
      { id: 3403, title: 'rule-change-category', downloadId: changeHash, seriesId: 3, episodeId: 33 },
    ]);
    await createSlowRule({
      privacyType: 'Private',
      minCompletionPercentage: 0,
      maxCompletionPercentage: 25,
      deletePrivateTorrentsFromClient: true,
    });
    await createSlowRule({
      privacyType: 'Private',
      minCompletionPercentage: 25,
      maxCompletionPercentage: 50,
      deletePrivateTorrentsFromClient: false,
    });
    await createSlowRule({
      privacyType: 'Private',
      minCompletionPercentage: 50,
      maxCompletionPercentage: 100,
      changeCategory: true,
    });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'SlowSpeedStrike', deletePrivate, 3);
    await waitForEventCount(api, 'SlowSpeedStrike', keepPrivate, 3);
    await waitForEventCount(api, 'SlowSpeedStrike', changeHash, 3);

    await expect
      .poll(async () => {
        const calls = await queueDeletes(mocks.arr);
        return calls.some((call) => call.id === 3401)
          && calls.some((call) => call.id === 3402)
          && calls.some((call) => call.id === 3403);
      }, { message: 'all three slow downloads should be handled at the limit', timeout: 30_000 })
      .toBe(true);

    const calls = await queueDeletes(mocks.arr);
    const removePrivate = calls.find((call) => call.id === 3401);
    expect(removePrivate?.removeFromClient, 'deletePrivateTorrentsFromClient should delete the private torrent').toBe(true);
    expect(removePrivate?.changeCategory).toBe(false);
    const keepPrivateCall = calls.find((call) => call.id === 3402);
    expect(keepPrivateCall?.removeFromClient, 'a private torrent must stay without the delete flag').toBe(false);
    expect(keepPrivateCall?.changeCategory).toBe(false);
    const changed = calls.find((call) => call.id === 3403);
    expect(changed?.changeCategory, 'changeCategory should recategorise instead of deleting').toBe(true);
    expect(changed?.removeFromClient).toBe(false);
  });

  test('MaxTimeHours strikes overtime downloads and resets when time recovers', async ({ api, mocks }) => {
    const overHash = uniqueHash();
    const underHash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      slowTorrent(overHash, 'slow-time-over', { eta: 7200 }),
      slowTorrent(underHash, 'slow-time-under', { eta: 1800 }),
    ]);
    await stubArrQueue(mocks, [
      { id: 3411, title: 'slow-time-over', downloadId: overHash, seriesId: 3, episodeId: 41 },
      { id: 3412, title: 'slow-time-under', downloadId: underHash, seriesId: 3, episodeId: 42 },
    ]);
    await createSlowRule({
      minSpeed: '',
      maxTimeHours: 1,
      resetStrikesOnProgress: true,
    });

    await runJob(token, 'QueueCleaner');
    await waitForEventCount(api, 'SlowTimeStrike', overHash, 1);
    expect(await eventsFor(api, 'SlowTimeStrike', underHash), 'a download under the time limit must not be struck')
      .toHaveLength(0);

    await stubQbitMock(mocks.downloadClient, [
      slowTorrent(overHash, 'slow-time-over', { eta: 1800 }),
      slowTorrent(underHash, 'slow-time-under', { eta: 1800 }),
    ], 1);
    await runJob(token, 'QueueCleaner');
    await waitForEventCount(api, 'StrikeReset', overHash, 1);
    expect(await eventsFor(api, 'SlowTimeStrike', overHash), 'recovered time should not add a strike')
      .toHaveLength(1);
    expect(await eventsFor(api, 'SlowTimeStrike', underHash)).toHaveLength(0);
  });

  test('ignoreWhileAltSpeedActive skips qBittorrent slow rules while limits are active', async ({ api, mocks }) => {
    const flaggedHash = uniqueHash();
    const controlHash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      slowTorrent(flaggedHash, 'alt-speed-skipped', { progress: 0.25, downloaded: 25_000 }),
      slowTorrent(controlHash, 'alt-speed-control', { progress: 0.75, downloaded: 75_000 }),
    ]);
    await mocks.downloadClient.stub({
      request: { method: 'GET', urlPath: '/api/v2/transfer/speedLimitsMode' },
      response: { status: 200, body: '1', headers: { 'Content-Type': 'text/plain' } },
      priority: 1,
    });
    await stubArrQueue(mocks, [
      { id: 3421, title: 'alt-speed-skipped', downloadId: flaggedHash, seriesId: 3, episodeId: 51 },
      { id: 3422, title: 'alt-speed-control', downloadId: controlHash, seriesId: 3, episodeId: 52 },
    ]);
    await createSlowRule({
      minCompletionPercentage: 0,
      maxCompletionPercentage: 50,
      ignoreWhileAltSpeedActive: true,
    });
    await createSlowRule({
      minCompletionPercentage: 50,
      maxCompletionPercentage: 100,
      ignoreWhileAltSpeedActive: false,
    });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'SlowSpeedStrike', controlHash, 3);

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 3422), {
        message: 'the control download was never removed',
        timeout: 30_000,
      })
      .toBe(true);

    expect(await eventsFor(api, 'SlowSpeedStrike', flaggedHash), 'alt speed active must skip the slow rule')
      .toHaveLength(0);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 3421)).toBe(false);
  });

  test('dry run keeps a separate strike count and never deletes', async ({ api, mocks }) => {
    const hash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      slowTorrent(hash, 'dry-run-slow'),
    ]);
    await stubArrQueue(mocks, [
      { id: 3431, title: 'dry-run-slow', downloadId: hash, seriesId: 3, episodeId: 61 },
    ]);
    await createSlowRule({});

    for (let run = 0; run < 2; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'SlowSpeedStrike', hash, 2);

    await api.general.patch({ dryRun: true });
    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }

    await expect
      .poll(async () => (await eventsFor(api, 'SlowSpeedStrike', hash)).filter((event) => event.isDryRun).length, {
        message: 'dry-run strikes should count separately from one',
        timeout: 30_000,
      })
      .toBe(3);

    const strikes = await eventsFor(api, 'SlowSpeedStrike', hash);
    const live = strikes.filter((event) => !event.isDryRun).map((event) => event.strikeCount ?? 0).sort();
    const dry = strikes.filter((event) => event.isDryRun).map((event) => event.strikeCount ?? 0).sort();
    expect(live, 'live strikes must stay separate from dry-run strikes').toEqual([1, 2]);
    expect(dry, 'dry-run strikes must count from one').toEqual([1, 2, 3]);
    expect(await queueDeletes(mocks.arr), 'dry run must not delete from the arr').toHaveLength(0);

    const marked = await eventsFor(api, 'DownloadMarkedForDeletion', hash);
    expect(marked.some((event) => event.isDryRun), 'a dry-run removal should be marked for deletion').toBe(true);
  });
});
