import { test, expect, TEST_CONFIG, farFutureCron } from '../fixtures/base';
import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { ArrStubs } from '../helpers/mocks';
import {
  cleanupQueueCheckEnvironment,
  setupQueueCheckEnvironment,
  stubQbitMock,
  uniqueHash,
} from '../helpers/queue-check';

interface WebhookBody {
  eventType: string;
  title: string;
  description: string;
  image?: string | null;
  data: Record<string, string>;
}

test.describe('Notifications: arr item without a poster', () => {
  test('a strike notification is still sent with a null image', async ({ mocks }) => {
    const token = await loginAndGetToken();
    const admin = new CleanuparrApi({ token });
    const baseline = await admin.queueCleaner.getJsonConfig();
    const suffix = `${Date.now()}-${Math.random().toString(36).slice(2, 7)}`;
    const hookPath = `/hook-no-poster-${suffix}`;
    const hash = uniqueHash();
    let providerId: string | undefined;

    try {
      await setupQueueCheckEnvironment(admin, { clientName: `qbit-no-poster-${Date.now()}` });
      await mocks.notify.stub({
        request: { method: 'POST', urlPath: hookPath },
        response: { status: 200 },
      });

      const provider = await admin.notifications.create('webhook', {
        name: `no-poster-${suffix}`,
        url: `${TEST_CONFIG.mocks.notifyUrl}${hookPath}`,
        method: 'Post',
        headers: [],
        isEnabled: true,
        includeImages: true,
        onFailedImportStrike: true,
      });
      const providerBody = await provider.text();
      expect(provider.status, providerBody).toBeLessThan(300);
      providerId = (JSON.parse(providerBody) as { id: string }).id;

      await stubQbitMock(mocks.downloadClient, [
        { hash, name: 'no-poster', progress: 0.5 },
      ]);
      await ArrStubs.applyArrDefaults(mocks.arr);
      await mocks.arr.stub({
        ...ArrStubs.arrRawQueueStub(
          JSON.stringify({
            page: 1,
            pageSize: 1,
            totalRecords: 1,
            records: [
              {
                id: 8001,
                downloadId: hash,
                seriesId: 1,
                episodeId: 1,
                title: 'no-poster',
                status: 'completed',
                trackedDownloadStatus: 'warning',
                trackedDownloadState: 'importFailed',
                protocol: 'torrent',
                size: 1024,
                sizeleft: 0,
                statusMessages: [
                  { title: 'no-poster', messages: ['Unable to import automatically'] },
                ],
                series: { images: [] },
              },
            ],
          }),
        ),
        priority: 1,
      });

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
          skipIfNotFoundInClient: true,
          patternMode: 'Include',
          patterns: ['Unable to import automatically'],
          forceImport: false,
          ignorePrivate: false,
          deletePrivate: false,
          changeCategory: false,
        },
      });
      expect(config.ok, `queue cleaner config update: ${config.status} ${await config.text()}`).toBe(true);

      await runJob(token, 'QueueCleaner');

      await expect
        .poll(async () => (await mocks.notify.findRequests({ method: 'POST', urlPath: hookPath })).length, {
          message: 'the strike notification was not sent for the item without a poster',
          timeout: 15_000,
        })
        .toBeGreaterThan(0);

      const request = (await mocks.notify.findRequests({ method: 'POST', urlPath: hookPath }))[0];
      const payload: WebhookBody = JSON.parse(request.body ?? '{}');
      expect(payload.eventType).toBe('failedImportStrike');
      expect(payload.title).toBe('Strike received with reason: FailedImport');
      expect(payload.description).toBe('no-poster');
      expect(payload.image).toBeNull();
      expect(payload.data.hash).toBe(hash.toLowerCase());
    } finally {
      if (providerId) {
        await admin.notifications.delete(providerId).catch(() => undefined);
      }
      await admin.queueCleaner.updateConfig(baseline).catch(() => undefined);
      await cleanupQueueCheckEnvironment(admin);
    }
  });
});
