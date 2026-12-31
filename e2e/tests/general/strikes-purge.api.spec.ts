import { randomUUID } from 'node:crypto';
import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { requireOk, runCleanup } from '../helpers/download-cleaner';
import { ArrStubs } from '../helpers/mocks';
import { configureQuietQueueCleaner } from '../helpers/queue-check';

test.describe('General — strikes purge', () => {
  test('POST /strikes/purge returns deletion counts', async ({ api }) => {
    const res = await api.general.purgeStrikes();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(body).toHaveProperty('deletedStrikes');
    expect(body).toHaveProperty('deletedItems');
    expect(typeof body.deletedStrikes).toBe('number');
    expect(typeof body.deletedItems).toBe('number');
  });

  test('after purge, /api/strikes returns no items', async ({ api }) => {
    await api.general.purgeStrikes();
    const list = await (await api.strikes.list()).json();
    expect(list.items).toEqual([]);
    expect(list.totalCount).toBe(0);
  });

  test('purge deletes existing strikes and their download items', async ({ api, mocks }, testInfo) => {
    test.setTimeout(90_000);
    const token = await loginAndGetToken();
    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const marker = `purge-${suffix}`;
    const title = `Purge Strike ${marker}`;
    const hash = `PURGE-${suffix}`;
    const originalConfig = await api.queueCleaner.getJsonConfig();
    let instanceId: string | undefined;

    const listStrikes = async (): Promise<Array<{ title: string; downloadItemId: string }>> => {
      const res = await api.strikes.list({ pageSize: 200, search: marker });
      expect(res.status).toBe(200);
      const body = await res.json();
      return body.items ?? [];
    };

    try {
      await configureQuietQueueCleaner(api, {
        failedImport: {
          ...(originalConfig.failedImport as Record<string, unknown>),
          maxStrikes: 3,
          skipIfNotFoundInClient: false,
          patternMode: 'Include',
          patterns: ['Unable to import automatically'],
        },
      });

      const created = await api.arr.createInstance('sonarr', {
        name: `strikes-purge-${suffix}`,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: `strikes-purge-key-${suffix}`,
        version: 3,
        enabled: true,
      });
      expect(created.status).toBeLessThan(300);
      instanceId = (await created.json()).id;

      const queueBody = JSON.stringify({
        page: 1,
        pageSize: 1,
        totalRecords: 1,
        records: [
          {
            id: 6401,
            title,
            downloadId: hash,
            seriesId: 710,
            episodeId: 711,
            status: 'warning',
            trackedDownloadStatus: 'warning',
            trackedDownloadState: 'importFailed',
            protocol: 'torrent',
            size: 1024,
            sizeleft: 0,
            statusMessages: [{ title, messages: ['Unable to import automatically'] }],
          },
        ],
      });
      await mocks.arr.resetMappings();
      await mocks.arr.stub({ ...ArrStubs.arrRawQueueStub(queueBody), priority: 1 });

      await runJob(token, 'QueueCleaner');

      await expect.poll(async () => (await listStrikes()).length, { timeout: 20_000 }).toBe(1);
      expect((await listStrikes())[0].title).toBe(title);

      const purgeRes = await api.general.purgeStrikes();
      expect(purgeRes.status).toBe(200);
      const purgeBody = (await purgeRes.json()) as { deletedStrikes: number; deletedItems: number };
      expect(purgeBody.deletedStrikes).toBeGreaterThanOrEqual(1);
      expect(purgeBody.deletedItems).toBeGreaterThanOrEqual(1);
      expect(await listStrikes()).toEqual([]);
    } finally {
      await runCleanup(testInfo, [
        () => requireOk(api.queueCleaner.updateConfig(originalConfig), 'restoreQueueCleaner'),
        async () => {
          if (instanceId) {
            await requireOk(api.arr.deleteInstance('sonarr', instanceId), 'deleteArrInstance', true);
          }
        },
        async () => {
          for (const item of await listStrikes()) {
            await requireOk(api.strikes.delete(item.downloadItemId), 'deleteStrikes', true);
          }
        },
      ]);
    }
  });

  test('POST requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.general.purgeStrikes();
    expect(res.status).toBe(401);
  });
});
