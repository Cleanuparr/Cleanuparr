import { randomUUID } from 'node:crypto';
import { test, expect, TEST_CONFIG, farFutureCron } from '../fixtures/base';
import { ArrStubs } from '../helpers/mocks';
import type { MockServers } from '../helpers/mocks';
import { webhookPayloads } from '../helpers/webhook';

const SAMPLE_REASON = 'Unable to determine if file is a sample';
const RECORD_ID = 5150;
const SERIES_ID = 7;
const EPISODE_ID = 9;

function emptyQueueBody(): string {
  return JSON.stringify({ page: 1, pageSize: 50, totalRecords: 0, records: [] });
}

function queueBody(downloadId: string): string {
  return JSON.stringify({
    page: 1,
    pageSize: 50,
    totalRecords: 1,
    records: [
      {
        id: RECORD_ID,
        seriesId: SERIES_ID,
        episodeId: EPISODE_ID,
        title: 'force.import.s01e01',
        status: 'completed',
        trackedDownloadStatus: 'warning',
        trackedDownloadState: 'importPending',
        downloadId,
        protocol: 'torrent',
        size: 32768,
        sizeleft: 0,
        statusMessages: [{ title: 'force.import.s01e01.mkv', messages: [SAMPLE_REASON] }],
      },
    ],
  });
}

function candidate(downloadId: string): Record<string, unknown> {
  return {
    id: 1,
    path: '/downloads/force.import.s01e01.mkv',
    relativePath: 'force.import.s01e01.mkv',
    folderName: null,
    downloadId,
    indexerFlags: 0,
    releaseType: 'singleEpisode',
    quality: { quality: { id: 3, name: 'WEBDL-1080p' }, revision: { version: 1, real: 0 } },
    languages: [{ id: 1, name: 'English' }],
    series: { id: SERIES_ID },
    episodes: [{ id: EPISODE_ID }],
    rejections: [{ reason: SAMPLE_REASON, type: 'permanent' }],
  };
}

async function manualImportCommands(mocks: MockServers, downloadId: string): Promise<number> {
  const requests = await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' });
  return requests
    .map((request) => (request.body ? JSON.parse(request.body) : {}))
    .filter((body) => body.Name === 'ManualImport')
    .filter(
      (body) =>
        (body.Files ?? []).some(
          (file: { DownloadId?: string }) => file.DownloadId === downloadId,
        ),
    ).length;
}

test.describe.serial('Notifications: force import', () => {
  test('force imported notifies only subscribed providers', async ({ api, mocks }) => {
    test.setTimeout(120_000);

    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const downloadId = `HASH-FORCE-NOTIFY-${suffix.toUpperCase()}`.replace(/[^A-F0-9]/g, '').padEnd(40, '0').slice(0, 40);
    const hookPath = `/hook-force-${suffix}`;
    const controlPath = `/hook-force-control-${suffix}`;
    const savedConfig = await api.queueCleaner.getJsonConfig();
    const providerIds: string[] = [];
    let instanceId: string | undefined;

    try {
      await mocks.notify.stubMany([
        { request: { method: 'POST', urlPath: hookPath }, response: { status: 200 } },
        { request: { method: 'POST', urlPath: controlPath }, response: { status: 200 } },
      ]);

      const subscribed = await api.notifications.create('webhook', {
        name: `force-import-${suffix}`,
        url: `${TEST_CONFIG.mocks.notifyUrl}${hookPath}`,
        method: 'Post',
        headers: [],
        isEnabled: true,
        onForceImported: true,
      });
      expect(subscribed.status).toBeLessThan(300);
      providerIds.push((await subscribed.json()).id);

      const control = await api.notifications.create('webhook', {
        name: `force-import-control-${suffix}`,
        url: `${TEST_CONFIG.mocks.notifyUrl}${controlPath}`,
        method: 'Post',
        headers: [],
        isEnabled: true,
        onQueueItemDeleted: true,
      });
      expect(control.status).toBeLessThan(300);
      providerIds.push((await control.json()).id);

      const updated = await api.queueCleaner.updateConfig({
        ...savedConfig,
        cronExpression: farFutureCron(),
        useAdvancedScheduling: true,
        ignoredDownloads: [],
        failedImport: {
          ...(savedConfig.failedImport as Record<string, unknown>),
          maxStrikes: 0,
          patternMode: 'Exclude',
          patterns: [],
          forceImport: true,
          forceImportMaxTries: 3,
        },
      });
      expect(updated.ok, await updated.text()).toBe(true);

      await ArrStubs.applyArrDefaults(mocks.arr);
      await mocks.arr.stub(ArrStubs.arrRawQueueStub(queueBody(downloadId)));
      await mocks.arr.stub(ArrStubs.arrManualImportStub(downloadId, [candidate(downloadId)]));
      await mocks.arr.stub(ArrStubs.arrCommandTriggerStub());
      await mocks.arr.stub(ArrStubs.arrCommandListStub([]));

      const created = await api.arr.createInstance('sonarr', {
        name: `force-import-notify-${suffix}`,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: 'k',
        version: 4,
        enabled: true,
      });
      const createdBody = await created.text();
      expect(created.ok, createdBody).toBe(true);
      instanceId = (JSON.parse(createdBody) as { id: string }).id;

      await expect
        .poll(
          async () => {
            await api.jobs.trigger('QueueCleaner');
            return manualImportCommands(mocks, downloadId);
          },
          { message: 'force import never sent ManualImport', timeout: 60_000, intervals: [2_000] },
        )
        .toBeGreaterThan(0);

      await mocks.arr.stub(ArrStubs.arrHistoryStub(1, downloadId));
      await mocks.arr.stub(ArrStubs.arrRawQueueStub(emptyQueueBody()));

      await expect
        .poll(
          async () => {
            await api.jobs.trigger('QueueCleaner');
            return (await webhookPayloads(mocks.notify, hookPath)).filter(
              (p) => p.eventType === 'forceImported',
            ).length;
          },
          { message: 'the force imported notification was not sent', timeout: 60_000, intervals: [2_000] },
        )
        .toBeGreaterThan(0);

      const [payload] = (await webhookPayloads(mocks.notify, hookPath)).filter(
        (p) => p.eventType === 'forceImported',
      );
      expect(payload.title).toBe('Imported a download the arr had blocked');
      expect(payload.description).toBe('force.import.s01e01');
      expect(payload.data.hash).toBe(downloadId.toLowerCase());

      // Providers get the event one after another, so give a wrong call time to arrive.
      await new Promise((resolve) => setTimeout(resolve, 3_000));
      expect(await webhookPayloads(mocks.notify, controlPath)).toHaveLength(0);
    } finally {
      for (const id of providerIds) {
        await api.notifications.delete(id).catch(() => undefined);
      }
      if (instanceId) {
        await api.arr.deleteInstance('sonarr', instanceId).catch(() => undefined);
      }
      await api.queueCleaner.updateConfig(savedConfig).catch(() => undefined);
    }
  });
});
