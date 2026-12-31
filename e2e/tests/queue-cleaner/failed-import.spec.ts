import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { ArrStubs } from '../helpers/mocks';
import type { MockServers, WireMockClient } from '../helpers/mocks';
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

async function setQueueCleaner(failedImport: Record<string, unknown>, ignoredDownloads: string[] = []): Promise<void> {
  const res = await admin.queueCleaner.updateConfig({
    ...baselineQc,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ignoredDownloads,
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

function importCandidate(downloadId: string): Record<string, unknown> {
  return {
    id: 1,
    path: '/downloads/ignored-failed-import.mkv',
    relativePath: 'ignored-failed-import.mkv',
    folderName: null,
    downloadId,
    indexerFlags: 0,
    releaseType: 'singleEpisode',
    quality: { quality: { id: 3, name: 'WEBDL-1080p' }, revision: { version: 1, real: 0 } },
    languages: [{ id: 1, name: 'English' }],
    series: { id: 9 },
    episodes: [{ id: 91 }],
    rejections: [{ reason: 'Unable to determine if file is a sample', type: 'permanent' }],
  };
}

async function manualImportCommands(mocks: MockServers, downloadId: string): Promise<Array<Record<string, any>>> {
  const requests = await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' });
  return requests
    .map((request) => (request.body ? JSON.parse(request.body) : {}))
    .filter((body) => body.Name === 'ManualImport')
    .filter((body) => (body.Files ?? []).some((file: Record<string, any>) => file.DownloadId === downloadId));
}

async function torrentDeleteRequests(mocks: { downloadClient: WireMockClient }): Promise<number> {
  const requests = await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/api/v2/torrents/delete' });
  return requests.length;
}

test.describe.serial('Queue Cleaner failed imports', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();
    const sonarrConfig = (await (await admin.arr.getConfig('sonarr')).json()) as { failedImportMaxStrikes: number };
    baselineSonarrStrikes = sonarrConfig.failedImportMaxStrikes;

    await setupQueueCheckEnvironment(admin, { clientName: `qbit-failed-import-${Date.now()}` });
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

  test('ignorePrivate leaves a private failed import untouched while striking the public control', async ({ api, mocks }) => {
    const privateHash = uniqueHash();
    const publicHash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      { hash: privateHash, name: 'private-failed', progress: 0.5, isPrivate: true },
      { hash: publicHash, name: 'public-failed', progress: 0.5, isPrivate: false },
    ]);
    await stubArrQueue(mocks, [
      failedImportRecord(7001, 'private-failed', privateHash),
      failedImportRecord(7002, 'public-failed', publicHash),
    ]);
    await setQueueCleaner({ ignorePrivate: true });

    await runJob(token, 'QueueCleaner');
    await waitForEventCount(api, 'FailedImportStrike', publicHash, 1);

    expect(await eventsFor(api, 'FailedImportStrike', privateHash), 'a private download must be ignored')
      .toHaveLength(0);
    expect(await queueDeletes(mocks.arr)).toHaveLength(0);
  });

  test('deletePrivate off removes the private item from the arr queue but keeps it in the client', async ({ api, mocks }) => {
    const privateHash = uniqueHash();
    const publicHash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      { hash: privateHash, name: 'private-failed-limit', progress: 0.5, isPrivate: true },
      { hash: publicHash, name: 'public-failed-limit', progress: 0.5, isPrivate: false },
    ]);
    await stubArrQueue(mocks, [
      failedImportRecord(7011, 'private-failed-limit', privateHash),
      failedImportRecord(7012, 'public-failed-limit', publicHash),
    ]);
    await setQueueCleaner({ deletePrivate: false });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'FailedImportStrike', privateHash, 3);
    await waitForEventCount(api, 'FailedImportStrike', publicHash, 3);

    await expect
      .poll(async () => {
        const deletes = await queueDeletes(mocks.arr);
        return deletes.some((call) => call.id === 7011) && deletes.some((call) => call.id === 7012);
      }, {
        message: 'both failed imports should be removed from the arr queue at the strike limit',
        timeout: 30_000,
      })
      .toBe(true);

    const deletes = await queueDeletes(mocks.arr);
    expect(deletes.find((call) => call.id === 7011)?.removeFromClient).toBe(false);
    expect(deletes.find((call) => call.id === 7012)?.removeFromClient).toBe(true);
    expect(await torrentDeleteRequests(mocks), 'Cleanuparr must not delete the torrent from the client')
      .toBe(0);
  });

  test('changeCategory asks the arr to recategorise instead of removing', async ({ api, mocks }) => {
    const hash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      { hash, name: 'failed-change-category', progress: 0.5, isPrivate: true },
    ]);
    await stubArrQueue(mocks, [failedImportRecord(7021, 'failed-change-category', hash)]);
    await setQueueCleaner({ changeCategory: true, deletePrivate: false });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'FailedImportStrike', hash, 3);

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7021), {
        message: 'the arr was never asked to act at the strike limit',
        timeout: 30_000,
      })
      .toBe(true);

    const call = (await queueDeletes(mocks.arr)).find((entry) => entry.id === 7021);
    expect(call?.changeCategory).toBe(true);
    expect(call?.removeFromClient).toBe(false);
    expect(await torrentDeleteRequests(mocks)).toBe(0);
  });

  test('per-arr failedImportMaxStrikes overrides the queue cleaner limit', async ({ api, mocks }) => {
    const hash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      { hash, name: 'failed-arr-override', progress: 0.5, isPrivate: false },
    ]);
    await stubArrQueue(mocks, [failedImportRecord(7031, 'failed-arr-override', hash)]);
    await setQueueCleaner({ maxStrikes: 5 });

    const arrUpdate = await api.arr.updateConfig('sonarr', { failedImportMaxStrikes: 3 });
    expect(arrUpdate.ok, `sonarr config update: ${arrUpdate.status} ${await arrUpdate.text()}`).toBe(true);

    for (let run = 0; run < 2; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'FailedImportStrike', hash, 2);

    expect(await queueDeletes(mocks.arr), 'the queue cleaner limit of 5 must not remove it after 2 strikes')
      .toHaveLength(0);

    await runJob(token, 'QueueCleaner');
    await waitForEventCount(api, 'FailedImportStrike', hash, 3);

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7031), {
        message: 'the per-arr strike limit of 3 was never reached',
        timeout: 30_000,
      })
      .toBe(true);
  });

  test('ignored category is never struck or removed for a failed import', async ({ api, mocks }) => {
    const ignoredHash = uniqueHash();
    const controlHash = uniqueHash();
    const category = `ignored-strikes-${Date.now()}`;

    await stubQbitMock(mocks.downloadClient, [
      { hash: ignoredHash, name: 'ignored-strikes', progress: 0.5, category },
      { hash: controlHash, name: 'control-strikes', progress: 0.5 },
    ]);
    await stubArrQueue(mocks, [
      failedImportRecord(7051, 'ignored-strikes', ignoredHash),
      failedImportRecord(7052, 'control-strikes', controlHash),
    ]);
    await setQueueCleaner({}, [category]);

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'FailedImportStrike', controlHash, 3);
    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7052), {
        message: 'the control download was not removed at the strike limit',
        timeout: 30_000,
      })
      .toBe(true);

    expect(await eventsFor(api, 'FailedImportStrike', ignoredHash), 'an ignored download must not be struck').toHaveLength(0);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 7051), 'an ignored download must not be removed').toBe(false);
  });

  test('ignored category suppresses force import until the ignore entry is removed', async ({ api, mocks }) => {
    const hash = uniqueHash();
    const category = `ignored-failed-${Date.now()}`;

    await stubQbitMock(mocks.downloadClient, [
      { hash, name: 'ignored-failed-import', progress: 0.5, category },
    ]);
    await stubArrQueue(mocks, [
      failedImportRecord(7041, 'ignored-failed-import', hash, {
        trackedDownloadState: 'importBlocked',
        statusMessages: [{ title: 'ignored-failed-import.mkv', messages: ['Unable to determine if file is a sample'] }],
      }),
    ]);
    await mocks.arr.stubMany([
      ArrStubs.arrManualImportStub(hash, [importCandidate(hash)]),
      ArrStubs.arrCommandListStub([]),
      ArrStubs.arrCommandTriggerStub(),
    ]);

    const failedImport = { maxStrikes: 3, forceImport: true, forceImportMaxTries: 3 };
    await setQueueCleaner(failedImport, [category]);

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }

    expect(await manualImportCommands(mocks, hash), 'an ignored download must not be force imported').toHaveLength(0);

    await setQueueCleaner(failedImport, []);

    await expect
      .poll(async () => {
        await runJob(token, 'QueueCleaner');
        return (await manualImportCommands(mocks, hash)).length;
      }, {
        message: 'the download was never force imported after the ignore entry was removed',
        timeout: 60_000,
        intervals: [2_000],
      })
      .toBeGreaterThan(0);
  });
});
