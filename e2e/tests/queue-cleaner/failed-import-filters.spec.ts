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
  type QueueRecordSpec,
} from '../helpers/queue-check';
import { farFutureCron, test, expect } from '../fixtures/base';

let baselineQc: Record<string, unknown>;
let baselineSonarrStrikes: number;
let token: string;
let admin: CleanuparrApi;

async function setQueueCleaner(failedImport: Record<string, unknown>): Promise<void> {
  const res = await admin.queueCleaner.updateConfig({
    ...baselineQc,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ignoredDownloads: [],
    processNoContentId: false,
    downloadingMetadataMaxStrikes: 0,
    failedImport: {
      ...(baselineQc.failedImport as Record<string, unknown>),
      maxStrikes: 3,
      skipIfNotFoundInClient: true,
      patternMode: 'Exclude',
      patterns: [],
      forceImport: false,
      ignorePrivate: false,
      deletePrivate: false,
      changeCategory: false,
      ...failedImport,
    },
  });
  expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
}

function failedImportRecord(
  id: number,
  title: string,
  downloadId: string,
  overrides: Partial<QueueRecordSpec> = {},
): QueueRecordSpec {
  return {
    id,
    title,
    downloadId,
    seriesId: 9,
    episodeId: 91,
    status: 'completed',
    trackedDownloadStatus: 'warning',
    trackedDownloadState: 'importFailed',
    statusMessages: [{ title, messages: ['Unable to import automatically'] }],
    ...overrides,
  };
}

test.describe.serial('Queue Cleaner failed import filters and client limits', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();
    const sonarrConfig = (await (await admin.arr.getConfig('sonarr')).json()) as { failedImportMaxStrikes: number };
    baselineSonarrStrikes = sonarrConfig.failedImportMaxStrikes;

    await setupQueueCheckEnvironment(admin, { clientName: `qbit-failed-filters-${Date.now()}` });
  });

  test.afterEach(async () => {
    await admin.queueCleaner.updateConfig(baselineQc);
    const res = await admin.arr.updateConfig('sonarr', { failedImportMaxStrikes: baselineSonarrStrikes });
    expect(res.ok, `restore sonarr failedImportMaxStrikes: ${res.status}`).toBe(true);
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await admin.arr.updateConfig('sonarr', { failedImportMaxStrikes: baselineSonarrStrikes }).catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
  });

  test('skipIfNotFoundInClient true skips an item absent from every client', async ({ api, mocks }) => {
    const absentHash = uniqueHash();
    const controlHash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      { hash: controlHash, name: 'skip-not-found-control', progress: 0.5, isPrivate: false },
    ]);
    await mocks.downloadClient.stub({
      request: { method: 'GET', urlPath: '/api/v2/torrents/info' },
      response: { status: 200, jsonBody: [] },
      priority: 20,
    });
    await stubArrQueue(mocks, [
      failedImportRecord(7041, 'absent-from-client', absentHash),
      failedImportRecord(7042, 'skip-not-found-control', controlHash),
    ]);
    await setQueueCleaner({ skipIfNotFoundInClient: true });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'FailedImportStrike', controlHash, 3);

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7042), {
        message: 'the found failed import control was never removed',
        timeout: 30_000,
      })
      .toBe(true);

    expect(await eventsFor(api, 'FailedImportStrike', absentHash), 'an absent download must be skipped')
      .toHaveLength(0);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 7041)).toBe(false);
  });

  test('ignorePrivate skips a private download that the client deletes during the check', async ({ api, mocks }) => {
    const privateHash = uniqueHash();
    const publicHash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      { hash: privateHash, name: 'private-vanished', progress: 0.5, isPrivate: true },
      { hash: publicHash, name: 'public-vanished-control', progress: 0.5, isPrivate: false },
    ]);
    await mocks.downloadClient.stub({
      request: { method: 'GET', urlPath: '/api/v2/torrents/files' },
      response: { status: 404 },
      priority: 1,
    });
    await stubArrQueue(mocks, [
      failedImportRecord(7046, 'private-vanished', privateHash),
      failedImportRecord(7047, 'public-vanished-control', publicHash),
    ]);
    await setQueueCleaner({ skipIfNotFoundInClient: false, ignorePrivate: true });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'FailedImportStrike', publicHash, 3);

    expect(await eventsFor(api, 'FailedImportStrike', privateHash), 'a private download must be skipped')
      .toHaveLength(0);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 7046)).toBe(false);
  });

  test('ignorePrivate skips a private download that the client deletes before the tracker request', async ({ api, mocks }) => {
    const privateHash = uniqueHash();
    const publicHash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      { hash: privateHash, name: 'private-vanished-trackers', progress: 0.5, isPrivate: true },
      { hash: publicHash, name: 'public-vanished-trackers-control', progress: 0.5, isPrivate: false },
    ]);
    await mocks.downloadClient.stub({
      request: { method: 'GET', urlPath: '/api/v2/torrents/trackers' },
      response: { status: 404 },
      priority: 1,
    });
    await stubArrQueue(mocks, [
      failedImportRecord(7048, 'private-vanished-trackers', privateHash),
      failedImportRecord(7049, 'public-vanished-trackers-control', publicHash),
    ]);
    await setQueueCleaner({ skipIfNotFoundInClient: false, ignorePrivate: true });
    await admin.queueCleaner.patch({ ignoredDownloads: ['an-unused-category'] });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'FailedImportStrike', publicHash, 3);

    expect(await eventsFor(api, 'FailedImportStrike', privateHash), 'a private download must be skipped')
      .toHaveLength(0);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 7048)).toBe(false);
  });

  for (const { endpoint, ignoredDownloads } of [
    { endpoint: 'files', ignoredDownloads: [] },
    { endpoint: 'trackers', ignoredDownloads: ['an-unused-category'] },
  ]) {
    test(`skipIfNotFoundInClient true skips a download that vanishes before its ${endpoint} request`, async ({ api, mocks }) => {
      const vanishedHash = uniqueHash();
      const controlHash = uniqueHash();

      await stubQbitMock(mocks.downloadClient, [
        { hash: vanishedHash, name: `vanished-${endpoint}`, progress: 0.5, isPrivate: false },
        { hash: controlHash, name: `vanished-${endpoint}-control`, progress: 0.5, isPrivate: false },
      ]);
      await mocks.downloadClient.stub({
        request: {
          method: 'GET',
          urlPath: `/api/v2/torrents/${endpoint}`,
          queryParameters: { hash: { equalTo: vanishedHash } },
        },
        response: { status: 404 },
        priority: 1,
      });
      await stubArrQueue(mocks, [
        failedImportRecord(7050, `vanished-${endpoint}`, vanishedHash),
        failedImportRecord(7051, `vanished-${endpoint}-control`, controlHash),
      ]);
      await setQueueCleaner({ skipIfNotFoundInClient: true });
      await admin.queueCleaner.patch({ ignoredDownloads });

      for (let run = 0; run < 3; run++) {
        await runJob(token, 'QueueCleaner');
      }
      await waitForEventCount(api, 'FailedImportStrike', controlHash, 3);

      expect(await eventsFor(api, 'FailedImportStrike', vanishedHash), 'a vanished download must be skipped')
        .toHaveLength(0);
      expect((await queueDeletes(mocks.arr)).some((call) => call.id === 7050)).toBe(false);
    });
  }

  test('Exclude mode skips a matching pattern while a non-matching control is struck', async ({ api, mocks }) => {
    const excludedHash = uniqueHash();
    const controlHash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      { hash: excludedHash, name: 'excluded-message', progress: 0.5, isPrivate: false },
      { hash: controlHash, name: 'exclude-control', progress: 0.5, isPrivate: false },
    ]);
    await stubArrQueue(mocks, [
      failedImportRecord(7051, 'excluded-message', excludedHash),
      failedImportRecord(7052, 'exclude-control', controlHash, {
        statusMessages: [{ title: 'exclude-control', messages: ['Other import problem'] }],
      }),
    ]);
    await setQueueCleaner({ patternMode: 'Exclude', patterns: ['Unable to import'] });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'FailedImportStrike', controlHash, 3);

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7052), {
        message: 'the non-matching control was never removed',
        timeout: 30_000,
      })
      .toBe(true);

    expect(await eventsFor(api, 'FailedImportStrike', excludedHash), 'an excluded pattern must be skipped')
      .toHaveLength(0);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 7051)).toBe(false);
  });

  test('Include mode skips an unmatched pattern while a matching control is struck', async ({ api, mocks }) => {
    const unmatchedHash = uniqueHash();
    const controlHash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      { hash: unmatchedHash, name: 'unmatched-message', progress: 0.5, isPrivate: false },
      { hash: controlHash, name: 'include-control', progress: 0.5, isPrivate: false },
    ]);
    await stubArrQueue(mocks, [
      failedImportRecord(7061, 'unmatched-message', unmatchedHash, {
        statusMessages: [{ title: 'unmatched-message', messages: ['Other import problem'] }],
      }),
      failedImportRecord(7062, 'include-control', controlHash),
    ]);
    await setQueueCleaner({ patternMode: 'Include', patterns: ['Unable to import'] });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'FailedImportStrike', controlHash, 3);

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7062), {
        message: 'the matching control was never removed',
        timeout: 30_000,
      })
      .toBe(true);

    expect(await eventsFor(api, 'FailedImportStrike', unmatchedHash), 'an unmatched include pattern must be skipped')
      .toHaveLength(0);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 7061)).toBe(false);
  });

  test('deletePrivate on removes a private failed import from the client', async ({ api, mocks }) => {
    const privateHash = uniqueHash();
    const publicHash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      { hash: privateHash, name: 'private-failed-delete', progress: 0.5, isPrivate: true },
      { hash: publicHash, name: 'public-failed-delete', progress: 0.5, isPrivate: false },
    ]);
    await stubArrQueue(mocks, [
      failedImportRecord(7071, 'private-failed-delete', privateHash),
      failedImportRecord(7072, 'public-failed-delete', publicHash),
    ]);
    await setQueueCleaner({ deletePrivate: true });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'FailedImportStrike', privateHash, 3);
    await waitForEventCount(api, 'FailedImportStrike', publicHash, 3);

    await expect
      .poll(async () => {
        const deletes = await queueDeletes(mocks.arr);
        return deletes.some((call) => call.id === 7071) && deletes.some((call) => call.id === 7072);
      }, { message: 'both failed imports should be removed at the strike limit', timeout: 30_000 })
      .toBe(true);

    const deletes = await queueDeletes(mocks.arr);
    expect(deletes.find((call) => call.id === 7071)?.removeFromClient).toBe(true);
    expect(deletes.find((call) => call.id === 7072)?.removeFromClient).toBe(true);
  });

  test('per-arr failedImportMaxStrikes 0 disables failed-import checks despite a global limit', async ({ api, mocks }) => {
    const disabledHash = uniqueHash();
    const slowHash = uniqueHash();

    const rule = await admin.queueCleaner.createRule('slow', {
      name: `failed-import-disable-control-${Date.now()}`,
      enabled: true,
      maxStrikes: 3,
      privacyType: 'Both',
      contentType: 'All',
      minCompletionPercentage: 0,
      maxCompletionPercentage: 100,
      deletePrivateTorrentsFromClient: true,
      changeCategory: false,
      resetStrikesOnProgress: false,
      minSpeed: '100KB',
      maxTimeHours: 0,
      ignoreAboveSize: null,
      ignoreWhileAltSpeedActive: false,
    });
    const ruleBody = await rule.text();
    expect(rule.status, ruleBody).toBeLessThan(300);
    const ruleId = (JSON.parse(ruleBody) as { id: string }).id;

    try {
      await stubQbitMock(mocks.downloadClient, [
        { hash: disabledHash, name: 'arr-limit-zero', progress: 0.5, isPrivate: false },
        { hash: slowHash, name: 'arr-limit-zero-control', progress: 0.5, downloadSpeed: 1024, size: 100 * 1024, downloaded: 50 * 1024, isPrivate: false },
      ]);
      await stubArrQueue(mocks, [
        failedImportRecord(7081, 'arr-limit-zero', disabledHash),
        { id: 7082, title: 'arr-limit-zero-control', downloadId: slowHash, seriesId: 9, episodeId: 93 },
      ]);
      await setQueueCleaner({ maxStrikes: 5 });

      const arrUpdate = await api.arr.updateConfig('sonarr', { failedImportMaxStrikes: 0 });
      expect(arrUpdate.ok, `sonarr config update: ${arrUpdate.status} ${await arrUpdate.text()}`).toBe(true);

      for (let run = 0; run < 3; run++) {
        await runJob(token, 'QueueCleaner');
      }
      await waitForEventCount(api, 'SlowSpeedStrike', slowHash, 3);

      await expect
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7082), {
          message: 'the slow-rule control was never removed',
          timeout: 30_000,
        })
        .toBe(true);

      expect(await eventsFor(api, 'FailedImportStrike', disabledHash), 'failed import checks must be disabled')
        .toHaveLength(0);
      expect((await queueDeletes(mocks.arr)).some((call) => call.id === 7081)).toBe(false);
    } finally {
      await admin.queueCleaner.deleteRule('slow', ruleId).catch(() => undefined);
    }
  });
});
