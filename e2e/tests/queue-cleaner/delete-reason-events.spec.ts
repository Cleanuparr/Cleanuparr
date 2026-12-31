import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import {
  cleanupQueueCheckEnvironment,
  eventsFor,
  setupQueueCheckEnvironment,
  stubArrQueue,
  stubQbitMock,
  uniqueHash,
} from '../helpers/queue-check';
import { runCleanup } from '../helpers/download-cleaner';
import { farFutureCron, test, expect } from '../fixtures/base';

let baselineQc: Record<string, unknown>;
let token: string;
let admin: CleanuparrApi;
type RuleKind = 'slow' | 'stall';
const rules: Array<{ kind: RuleKind; id: string }> = [];

async function configureQueueCleaner(overrides: Record<string, unknown> = {}): Promise<void> {
  const res = await admin.queueCleaner.updateConfig({
    ...baselineQc,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ignoredDownloads: [],
    processNoContentId: false,
    downloadingMetadataMaxStrikes: 0,
    failedImport: { ...(baselineQc.failedImport as Record<string, unknown>), maxStrikes: 0 },
    errored: { ...(baselineQc.errored as Record<string, unknown>), maxStrikes: 0 },
    ...overrides,
  });
  expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
}

async function addRule(kind: RuleKind, overrides: Record<string, unknown>): Promise<void> {
  const common = {
    name: `${kind}-reason-${Date.now()}-${rules.length}`,
    enabled: true,
    maxStrikes: 3,
    privacyType: 'Both',
    contentType: 'All',
    deletePrivateTorrentsFromClient: false,
    changeCategory: false,
    resetStrikesOnProgress: false,
    ...(kind === 'stall'
      ? { minimumProgress: null }
      : { minSpeed: '100KB', maxTimeHours: 0, ignoreAboveSize: null, ignoreWhileAltSpeedActive: false }),
  };
  const res = await admin.queueCleaner.createRule(kind, { ...common, ...overrides });
  const body = await res.text();
  expect(res.status, body).toBe(201);
  rules.push({ kind, id: (JSON.parse(body) as { id: string }).id });
}

async function expectDeleteReason(hash: string, reason: string): Promise<void> {
  await expect.poll(
    async () => (await eventsFor(admin, 'QueueItemDeleted', hash))[0]?.deleteReason,
    { message: `expected a QueueItemDeleted event with reason ${reason} for ${hash}`, timeout: 30_000, intervals: [500] },
  ).toBe(reason);
}

test.describe.serial('Queue Cleaner removal reasons', () => {
  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();
    await setupQueueCheckEnvironment(admin, { clientName: `qbit-removal-reasons-${Date.now()}` });
  });

  test.afterEach(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      async () => {
        const res = await admin.queueCleaner.updateConfig(baselineQc);
        expect(res.ok, `restore queue cleaner config: ${res.status}`).toBe(true);
      },
      ...rules.splice(0).map((rule) => async () => {
        const res = await admin.queueCleaner.deleteRule(rule.kind, rule.id);
        expect([200, 204, 404]).toContain(res.status);
      }),
    ]);
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      async () => {
        const res = await admin.queueCleaner.updateConfig(baselineQc);
        expect(res.ok, `restore queue cleaner config: ${res.status}`).toBe(true);
      },
      () => cleanupQueueCheckEnvironment(admin),
    ]);
  });

  test('stalled, slow speed and slow time removals show their reasons', async ({ mocks }) => {
    test.setTimeout(120_000);
    await configureQueueCleaner();
    await addRule('stall', { maxCompletionPercentage: 20 });
    await addRule('slow', {
      minCompletionPercentage: 20,
      maxCompletionPercentage: 40,
      minSpeed: '100KB',
      maxTimeHours: 0,
    });
    await addRule('slow', {
      minCompletionPercentage: 40,
      maxCompletionPercentage: 60,
      minSpeed: '',
      maxTimeHours: 1,
    });

    const stalledHash = uniqueHash();
    const slowSpeedHash = uniqueHash();
    const slowTimeHash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      { hash: stalledHash, name: 'stalled-reason', progress: 0.1, state: 'stalledDL', size: 100_000, downloaded: 10_000 },
      { hash: slowSpeedHash, name: 'slow-speed-reason', progress: 0.3, state: 'downloading', downloadSpeed: 1024, size: 100_000, downloaded: 30_000 },
      { hash: slowTimeHash, name: 'slow-time-reason', progress: 0.5, state: 'downloading', downloadSpeed: 1024, eta: 7200, size: 100_000, downloaded: 50_000 },
    ]);
    await stubArrQueue(mocks, [
      { id: 5001, title: 'stalled-reason', downloadId: stalledHash, seriesId: 1, episodeId: 11 },
      { id: 5002, title: 'slow-speed-reason', downloadId: slowSpeedHash, seriesId: 1, episodeId: 12 },
      { id: 5003, title: 'slow-time-reason', downloadId: slowTimeHash, seriesId: 1, episodeId: 13 },
    ]);

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }

    await expectDeleteReason(stalledHash, 'Stalled');
    await expectDeleteReason(slowSpeedHash, 'SlowSpeed');
    await expectDeleteReason(slowTimeHash, 'SlowTime');
  });

  test('downloading metadata and errored removals show their reasons', async ({ mocks }) => {
    test.setTimeout(120_000);
    await configureQueueCleaner({
      downloadingMetadataMaxStrikes: 3,
      errored: { maxStrikes: 3, ignorePrivate: false, deletePrivate: true, changeCategory: false },
    });
    await mocks.downloadClient.stub({
      request: { method: 'POST', urlPath: '/api/v2/torrents/resume' },
      response: { status: 200, body: '' },
    });

    const metadataHash = uniqueHash();
    const erroredHash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      { hash: metadataHash, name: 'metadata-reason', progress: 0.5, state: 'metaDL', size: 100_000, downloaded: 50_000 },
      { hash: erroredHash, name: 'errored-reason', progress: 0.5, state: 'error', size: 100_000, downloaded: 50_000 },
    ]);
    await stubArrQueue(mocks, [
      { id: 5004, title: 'metadata-reason', downloadId: metadataHash, seriesId: 1, episodeId: 14 },
      { id: 5005, title: 'errored-reason', downloadId: erroredHash, seriesId: 1, episodeId: 15 },
    ]);

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }

    await expectDeleteReason(metadataHash, 'DownloadingMetadata');
    await expectDeleteReason(erroredHash, 'Errored');
  });
});
