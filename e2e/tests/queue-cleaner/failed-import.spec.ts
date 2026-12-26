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
  type QueueRecordSpec,
} from '../helpers/queue-check';
import { farFutureCron, test, expect, TEST_CONFIG } from '../fixtures/base';

let baselineQc: Record<string, unknown>;
let baselineSonarrStrikes: number;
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

async function torrentDeleteRequests(mocks: { downloadClient: import('../helpers/mocks').WireMockClient }): Promise<number> {
  const requests = await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/api/v2/torrents/delete' });
  return requests.length;
}

test.describe.serial('Queue Cleaner failed imports', () => {
  test.beforeAll(async () => {
    admin = new CleanuparrApi({ token: await loginAndGetToken() });
    baselineQc = await admin.queueCleaner.getJsonConfig();
    const sonarrConfig = (await (await admin.arr.getConfig('sonarr')).json()) as { failedImportMaxStrikes: number };
    baselineSonarrStrikes = sonarrConfig.failedImportMaxStrikes;

    await deleteAllDownloadClients(admin);
    await deleteAllInstances(admin, 'sonarr');
    await deleteAllInstances(admin, 'radarr');
    await deleteAllQueueRules(admin, 'slow');
    await deleteAllQueueRules(admin, 'stall');

    const client = await admin.downloadClient.create(
      buildDownloadClientPayload('qbittorrent', {
        name: `qbit-failed-import-${Date.now()}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
      }),
    );
    expect(client.status, await client.text()).toBeLessThan(300);

    const instance = await admin.arr.createInstance('sonarr', {
      name: `sonarr-failed-import-${Date.now()}`,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'k',
      version: 4,
      enabled: true,
    });
    expect(instance.status, await instance.text()).toBeLessThan(300);
  });

  test.afterEach(async () => {
    await admin.queueCleaner.updateConfig(baselineQc);
    const res = await admin.arr.updateConfig('sonarr', { failedImportMaxStrikes: baselineSonarrStrikes });
    expect(res.ok, `restore sonarr failedImportMaxStrikes: ${res.status}`).toBe(true);
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await admin.arr.updateConfig('sonarr', { failedImportMaxStrikes: baselineSonarrStrikes }).catch(() => undefined);
    await deleteAllInstances(admin, 'sonarr');
    await deleteAllDownloadClients(admin);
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

    expect((await api.jobs.trigger('QueueCleaner')).status).toBeLessThan(300);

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

    for (let run = 1; run <= 3; run++) {
      expect((await api.jobs.trigger('QueueCleaner')).status).toBeLessThan(300);
      await waitForEventCount(api, 'FailedImportStrike', privateHash, run);
      await waitForEventCount(api, 'FailedImportStrike', publicHash, run);
    }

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

    for (let run = 1; run <= 3; run++) {
      expect((await api.jobs.trigger('QueueCleaner')).status).toBeLessThan(300);
      await waitForEventCount(api, 'FailedImportStrike', hash, run);
    }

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

    for (let run = 1; run <= 2; run++) {
      expect((await api.jobs.trigger('QueueCleaner')).status).toBeLessThan(300);
      await waitForEventCount(api, 'FailedImportStrike', hash, run);
    }

    expect(await queueDeletes(mocks.arr), 'the queue cleaner limit of 5 must not remove it after 2 strikes')
      .toHaveLength(0);

    expect((await api.jobs.trigger('QueueCleaner')).status).toBeLessThan(300);

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7031), {
        message: 'the per-arr strike limit of 3 was never reached',
        timeout: 30_000,
      })
      .toBe(true);
  });
});
