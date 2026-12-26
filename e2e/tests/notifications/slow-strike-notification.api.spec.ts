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
  data: Record<string, string>;
}

test.describe('Notifications: slow strike', () => {
  test('a slow strike sends a notification', async ({ mocks }) => {
    const token = await loginAndGetToken();
    const admin = new CleanuparrApi({ token });
    const baseline = await admin.queueCleaner.getJsonConfig();
    const suffix = `${Date.now()}-${Math.random().toString(36).slice(2, 7)}`;
    const hookPath = `/hook-slow-strike-${suffix}`;
    const ruleName = `slow-strike-rule-${suffix}`;
    const hash = uniqueHash();
    let providerId: string | undefined;
    let ruleId: string | undefined;

    try {
      await setupQueueCheckEnvironment(admin, { clientName: `qbit-slow-notify-${Date.now()}` });
      await mocks.notify.stub({
        request: { method: 'POST', urlPath: hookPath },
        response: { status: 200 },
      });

      const provider = await admin.notifications.create('webhook', {
        name: `slow-strike-${suffix}`,
        url: `${TEST_CONFIG.mocks.notifyUrl}${hookPath}`,
        method: 'Post',
        headers: [],
        isEnabled: true,
        onSlowStrike: true,
      });
      const providerBody = await provider.text();
      expect(provider.status, providerBody).toBeLessThan(300);
      providerId = (JSON.parse(providerBody) as { id: string }).id;

      await stubQbitMock(mocks.downloadClient, [
        {
          hash,
          name: 'slow-strike',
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
            pageSize: 1,
            totalRecords: 1,
            records: [
              {
                id: 8101,
                downloadId: hash,
                seriesId: 1,
                episodeId: 1,
                title: 'slow-strike',
                status: 'downloading',
                trackedDownloadStatus: 'ok',
                trackedDownloadState: 'downloading',
                protocol: 'torrent',
                size: 102400,
                sizeleft: 51200,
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
        failedImport: { ...(baseline.failedImport as Record<string, unknown>), maxStrikes: 0 },
      });
      expect(config.ok, `queue cleaner config update: ${config.status} ${await config.text()}`).toBe(true);

      const rule = await admin.queueCleaner.createRule('slow', {
        name: ruleName,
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

      await runJob(token, 'QueueCleaner');

      await expect
        .poll(async () => (await mocks.notify.findRequests({ method: 'POST', urlPath: hookPath })).length, {
          message: 'the slow strike notification was not sent',
          timeout: 15_000,
        })
        .toBeGreaterThan(0);

      const request = (await mocks.notify.findRequests({ method: 'POST', urlPath: hookPath }))[0];
      const payload: WebhookBody = JSON.parse(request.body ?? '{}');
      expect(payload.eventType).toBe('slowSpeedStrike');
      expect(payload.title).toBe('Strike received with reason: SlowSpeed');
      expect(payload.data.strikeType).toBe('SlowSpeed');
      expect(payload.data.strikeCount).toBe('1');
      expect(payload.data.ruleName).toBe(ruleName);
      expect(payload.data.hash).toBe(hash.toLowerCase());
    } finally {
      if (providerId) {
        await admin.notifications.delete(providerId).catch(() => undefined);
      }
      if (ruleId) {
        await admin.queueCleaner.deleteRule('slow', ruleId).catch(() => undefined);
      }
      await admin.queueCleaner.updateConfig(baseline).catch(() => undefined);
      await cleanupQueueCheckEnvironment(admin);
    }
  });
});
