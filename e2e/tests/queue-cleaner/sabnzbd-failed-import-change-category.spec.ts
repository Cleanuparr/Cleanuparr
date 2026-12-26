import { CleanuparrApi } from '../helpers/api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import {
  cleanupQueueCheckEnvironment,
  eventsFor,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubArrQueue,
  waitForEventCount,
} from '../helpers/queue-check';
import { SabnzbdDriver } from '../helpers/usenet-clients/sabnzbd';
import { farFutureCron, test, expect } from '../fixtures/base';

const sab = new SabnzbdDriver();

let baselineQc: Record<string, unknown>;
let baselineSonarrStrikes: number;
let token: string;
let admin: CleanuparrApi;

test.describe.serial('Queue Cleaner failed import from SABnzbd with change category on', () => {
  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();
    const sonarrConfig = (await (await admin.arr.getConfig('sonarr')).json()) as { failedImportMaxStrikes: number };
    baselineSonarrStrikes = sonarrConfig.failedImportMaxStrikes;

    await sab.ready();
    await sab.clearAll();
    await sab.resumeQueue();

    const clientName = `sabnzbd-failed-import-${Date.now()}`;
    await setupQueueCheckEnvironment(admin, {
      clientName,
      client: buildDownloadClientPayload('sabnzbd', {
        name: clientName,
        host: sab.cleanuparrHost,
        apiKey: sab.apiKey,
      }),
    });
    const arrRes = await admin.arr.updateConfig('sonarr', { failedImportMaxStrikes: -1 });
    expect(arrRes.ok, `sonarr config update: ${arrRes.status} ${await arrRes.text()}`).toBe(true);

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
        changeCategory: true,
      },
    });
    expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await admin.arr.updateConfig('sonarr', { failedImportMaxStrikes: baselineSonarrStrikes }).catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
    await sab.clearAll().catch(() => undefined);
    await sab.resumeQueue().catch(() => undefined);
  });

  test('asks the arr to remove the usenet item from the client instead of recategorising', async ({ mocks }) => {
    test.setTimeout(120_000);
    await sab.pauseQueue();
    const nzoId = await sab.addMissingSegmentNzb(`failed-import-${Date.now().toString(36)}.bin`, '*');
    try {
      await expect
        .poll(async () => (await sab.listQueue()).some((slot) => slot.nzo_id === nzoId), {
          message: 'SABnzbd never queued the job',
          timeout: 30_000,
        })
        .toBe(true);

      await stubArrQueue(mocks, [
        {
          id: 8101,
          title: 'failed-import-usenet',
          downloadId: nzoId,
          protocol: 'usenet',
          seriesId: 8,
          episodeId: 81,
          status: 'completed',
          trackedDownloadStatus: 'warning',
          trackedDownloadState: 'importFailed',
          statusMessages: [{ title: 'failed-import-usenet', messages: ['Unable to import automatically'] }],
        },
      ]);

      for (let run = 0; run < 3; run++) {
        await runJob(token, 'QueueCleaner');
        await waitForEventCount(admin, 'FailedImportStrike', nzoId, run + 1);
      }

      await expect
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 8101), {
          message: 'the arr was never asked to remove the failed usenet import',
          timeout: 30_000,
        })
        .toBe(true);
      const call = (await queueDeletes(mocks.arr)).find((entry) => entry.id === 8101);
      expect(call?.changeCategory, 'a usenet failed import was asked to change category').toBe(false);
      expect(call?.removeFromClient, 'the usenet failed import was not removed from the client').toBe(true);
      const deleted = await eventsFor(admin, 'QueueItemDeleted', nzoId);
      expect(deleted.some((event) => event.deleteReason === 'FailedImport')).toBe(true);
    } finally {
      await sab.deleteQueueJob(nzoId, true).catch(() => undefined);
      await sab.resumeQueue();
    }
  });
});
