import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import {
  cleanupQueueCheckEnvironment,
  eventsFor,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubQbitMock,
  uniqueHash,
  waitForEventCount,
} from '../helpers/queue-check';
import { ArrStubs } from '../helpers/mocks';
import { farFutureCron, test, expect } from '../fixtures/base';

const NO_TITLE_ID = 7501;
const EMPTY_ID = 7502;
const AFTER_ID = 7503;

test.describe.serial('QueueCleaner: queue record validity', () => {
  test('a record without a title is processed, an empty downloadId is skipped, and later records still run', async ({
    api,
    mocks,
  }) => {
    const token = await loginAndGetToken();
    const admin = new CleanuparrApi({ token });
    const baseline = await admin.queueCleaner.getJsonConfig();
    const noTitleHash = uniqueHash();
    const afterHash = uniqueHash();
    let ruleId: string | undefined;

    try {
      await setupQueueCheckEnvironment(admin, { clientName: `qbit-validity-${Date.now()}` });

      await stubQbitMock(mocks.downloadClient, [
        {
          hash: noTitleHash,
          name: 'no-title-slow',
          progress: 0.5,
          downloadSpeed: 1024,
          size: 100 * 1024,
          downloaded: 50 * 1024,
        },
        {
          hash: afterHash,
          name: 'after-empty-slow',
          progress: 0.5,
          downloadSpeed: 1024,
          size: 100 * 1024,
          downloaded: 50 * 1024,
        },
      ]);

      await ArrStubs.applyArrDefaults(mocks.arr);
      await mocks.arr.stub({
        ...ArrStubs.arrRawQueueStub(
          JSON.stringify({
            page: 1,
            pageSize: 3,
            totalRecords: 3,
            records: [
              {
                id: NO_TITLE_ID,
                downloadId: noTitleHash,
                protocol: 'torrent',
                status: 'downloading',
                trackedDownloadStatus: 'ok',
                trackedDownloadState: 'downloading',
                seriesId: 1,
                episodeId: 1,
                size: 102400,
                sizeleft: 51200,
              },
              {
                id: EMPTY_ID,
                downloadId: '',
                title: 'empty-download-id',
                protocol: 'torrent',
                status: 'completed',
                trackedDownloadStatus: 'warning',
                trackedDownloadState: 'importFailed',
                seriesId: 2,
                episodeId: 2,
                statusMessages: [
                  { title: 'empty id', messages: ['Unable to import automatically'] },
                ],
                size: 1024,
                sizeleft: 0,
              },
              {
                id: AFTER_ID,
                title: 'after-empty-slow',
                downloadId: afterHash,
                protocol: 'torrent',
                status: 'downloading',
                trackedDownloadStatus: 'ok',
                trackedDownloadState: 'downloading',
                seriesId: 3,
                episodeId: 3,
                size: 102400,
                sizeleft: 51200,
              },
            ],
          }),
        ),
        priority: 1,
      });
      await mocks.arr.stub({ ...ArrStubs.arrQueueDeleteStub(), priority: 1 });

      const config = await admin.queueCleaner.updateConfig({
        ...baseline,
        cronExpression: farFutureCron(),
        useAdvancedScheduling: true,
        ignoredDownloads: [],
        processNoContentId: false,
        downloadingMetadataMaxStrikes: 0,
        errored: { ...(baseline.errored as Record<string, unknown>), maxStrikes: 0 },
        failedImport: {
          ...(baseline.failedImport as Record<string, unknown>),
          maxStrikes: 3,
          skipIfNotFoundInClient: false,
          patternMode: 'Include',
          patterns: ['Unable to import automatically'],
          forceImport: false,
          ignorePrivate: false,
          deletePrivate: false,
          changeCategory: false,
        },
      });
      expect(config.ok, `queue cleaner config update: ${config.status} ${await config.text()}`).toBe(true);

      const rule = await admin.queueCleaner.createRule('slow', {
        name: `slow-validity-${Date.now()}`,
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
      });
      const ruleBody = await rule.text();
      expect(rule.status, ruleBody).toBeLessThan(300);
      ruleId = (JSON.parse(ruleBody) as { id: string }).id;

      for (let run = 0; run < 3; run++) {
        await runJob(token, 'QueueCleaner');
      }

      await expect
        .poll(
          async () => {
            const deletes = await queueDeletes(mocks.arr);
            return (
              deletes.some((call) => call.id === NO_TITLE_ID) &&
              deletes.some((call) => call.id === AFTER_ID)
            );
          },
          { message: 'the title-less and later records should be removed at the strike limit', timeout: 30_000 },
        )
        .toBe(true);

      const deletes = await queueDeletes(mocks.arr);
      expect(deletes.some((call) => call.id === EMPTY_ID), 'the empty downloadId record must be skipped').toBe(false);
      expect(await eventsFor(admin, 'FailedImportStrike', ''), 'the empty downloadId record must not be struck')
        .toHaveLength(0);
      await waitForEventCount(admin, 'SlowSpeedStrike', noTitleHash, 3);
      await waitForEventCount(admin, 'SlowSpeedStrike', afterHash, 3);
    } finally {
      await admin.queueCleaner.updateConfig(baseline).catch(() => undefined);
      if (ruleId) {
        await admin.queueCleaner.deleteRule('slow', ruleId).catch(() => undefined);
      }
      await cleanupQueueCheckEnvironment(admin);
    }
  });
});
