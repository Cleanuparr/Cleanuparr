import { randomUUID } from 'node:crypto';
import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { runCleanup } from '../helpers/download-cleaner';
import { ArrStubs, type MockServers } from '../helpers/mocks';
import { configureQuietQueueCleaner } from '../helpers/queue-check';

interface StrikeItem {
  downloadItemId: string;
  downloadId: string;
  title: string;
  totalStrikes: number;
  strikesByType: Record<string, number>;
  latestStrikeAt: string;
  firstStrikeAt: string;
  isMarkedForRemoval: boolean;
  isRemoved: boolean;
  isReturning: boolean;
  hasDryRunStrikes: boolean;
  strikes: Array<{ id: string; type: string; createdAt: string; isDryRun: boolean }>;
}

test.describe('Core — strikes', () => {
  test('GET /api/strikes returns paginated payload', async ({ api }) => {
    const res = await api.strikes.list({ page: 1, pageSize: 10 });
    expect(res.status).toBe(200);
  });

  test('GET /recent returns array', async ({ api }) => {
    const res = await api.strikes.recent(5);
    expect(res.status).toBe(200);
    expect(Array.isArray(await res.json())).toBe(true);
  });

  test('GET /types returns string array', async ({ api }) => {
    const res = await api.strikes.types();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(Array.isArray(body)).toBe(true);
  });

  test('DELETE on unknown id returns 404 or 204', async ({ api }) => {
    const res = await api.strikes.delete('00000000-0000-0000-0000-000000000000');
    expect([204, 404, 400]).toContain(res.status);
  });

  test('filters by type and search, orders newest first, and deletes an existing item', async ({ api, mocks }, testInfo) => {
    test.setTimeout(90_000);

    const token = await loginAndGetToken();
    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const marker = `strike-${suffix}`;
    const titleA = `Strike Alpha ${marker}`;
    const titleB = `Strike Beta ${marker}`;
    const hashA = `STRIKE-ALPHA-${suffix}`;
    const hashB = `STRIKE-BETA-${suffix}`;
    const originalConfig = await api.queueCleaner.getJsonConfig();
    let instanceId: string | undefined;

    const queueBody = (records: Array<{ id: number; title: string; downloadId: string }>): string =>
      JSON.stringify({
        page: 1,
        pageSize: records.length,
        totalRecords: records.length,
        records: records.map((record) => ({
          ...record,
          seriesId: 700,
          episodeId: 701,
          status: 'warning',
          trackedDownloadStatus: 'warning',
          trackedDownloadState: 'importFailed',
          protocol: 'torrent',
          size: 1024,
          sizeleft: 0,
          statusMessages: [{ title: record.title, messages: ['Unable to import automatically'] }],
        })),
      });

    const stageQueue = async (mocks: MockServers, records: Array<{ id: number; title: string; downloadId: string }>): Promise<void> => {
      await mocks.arr.resetMappings();
      await mocks.arr.stub({ ...ArrStubs.arrRawQueueStub(queueBody(records)), priority: 1 });
    };

    const listStrikes = async (query: Record<string, unknown>): Promise<StrikeItem[]> => {
      const res = await api.strikes.list({ pageSize: 200, ...query });
      expect(res.status).toBe(200);
      const body = await res.json();
      return (body.items ?? []) as StrikeItem[];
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
        name: `strikes-filter-${suffix}`,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: `strikes-key-${suffix}`,
        version: 3,
        enabled: true,
      });
      expect(created.status).toBeLessThan(300);
      instanceId = (await created.json()).id;

      await stageQueue(mocks, [
        { id: 6301, title: titleA, downloadId: hashA },
        { id: 6302, title: titleB, downloadId: hashB },
      ]);
      await runJob(token, 'QueueCleaner');
      await expect.poll(async () => (await listStrikes({ search: marker })).length).toBe(2);

      await stageQueue(mocks, [{ id: 6301, title: titleA, downloadId: hashA }]);
      await runJob(token, 'QueueCleaner');
      await expect
        .poll(async () => (await listStrikes({ search: marker })).find((item) => item.title === titleA)?.totalStrikes)
        .toBe(2);

      const all = await listStrikes({ search: marker });
      expect(all).toHaveLength(2);
      expect(all[0].title).toBe(titleA);
      expect(all[1].title).toBe(titleB);
      expect(Date.parse(all[0].latestStrikeAt)).toBeGreaterThanOrEqual(Date.parse(all[1].latestStrikeAt));

      const itemA = all[0];
      expect(itemA).toMatchObject({
        downloadId: hashA.toLowerCase(),
        totalStrikes: 2,
        strikesByType: { FailedImport: 2 },
        isMarkedForRemoval: false,
        isRemoved: false,
        isReturning: false,
        hasDryRunStrikes: false,
      });
      expect(itemA.downloadItemId).toEqual(expect.any(String));
      expect(itemA.firstStrikeAt).toBeTruthy();
      expect(itemA.strikes).toHaveLength(2);
      expect(itemA.strikes.every((strike) => strike.type === 'FailedImport' && strike.isDryRun === false)).toBe(true);
      expect(Date.parse(itemA.strikes[0].createdAt)).toBeGreaterThanOrEqual(Date.parse(itemA.strikes[1].createdAt));

      const typed = await listStrikes({ search: marker, type: 'FailedImport' });
      expect(typed.map((item) => item.title).sort()).toEqual([titleA, titleB].sort());
      expect(await listStrikes({ search: marker, type: 'Stalled' })).toHaveLength(0);
      expect(await listStrikes({ search: `Strike Alpha ${marker}` })).toHaveLength(1);
      expect((await listStrikes({ search: `Strike Alpha ${marker}` }))[0].title).toBe(titleA);

      const hugeStrikes = await (await api.strikes.list({ search: marker, page: 2147483647, pageSize: 50 })).json();
      expect(hugeStrikes).toMatchObject({ items: [], totalCount: 2 });
      const firstEvents = await (await api.events.list({ page: 1, pageSize: 50 })).json();
      expect(firstEvents.items.length).toBeGreaterThan(0);
      const hugeEvents = await (await api.events.list({ page: 2147483647, pageSize: 50 })).json();
      expect(hugeEvents).toMatchObject({ items: [], totalCount: firstEvents.totalCount });

      const deleted = await api.strikes.delete(itemA.downloadItemId);
      expect(deleted.status).toBe(204);
      const afterDelete = await listStrikes({ search: marker });
      expect(afterDelete).toHaveLength(1);
      expect(afterDelete[0].title).toBe(titleB);
      expect(await listStrikes({ search: `Strike Alpha ${marker}` })).toHaveLength(0);
      expect((await api.strikes.delete(itemA.downloadItemId)).status).toBe(404);
    } finally {
      await runCleanup(testInfo, [
        () => api.queueCleaner.updateConfig(originalConfig),
        async () => {
          if (instanceId) {
            await api.arr.deleteInstance('sonarr', instanceId);
          }
        },
        async () => {
          for (const item of await listStrikes({ search: marker })) {
            await api.strikes.delete(item.downloadItemId);
          }
        },
      ]);
    }
  });

  test('GET requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.strikes.list();
    expect(res.status).toBe(401);
  });
});
