import { randomUUID } from 'node:crypto';
import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { requireOk, runCleanup } from '../helpers/download-cleaner';
import { ArrStubs } from '../helpers/mocks';
import { configureQuietQueueCleaner } from '../helpers/queue-check';

interface StrikeItem {
  downloadItemId: string;
  title: string;
}

test.describe('Core: strikes page', () => {
  test('shows a strike row, filters it out and renders the empty state', async ({ api, mocks, authenticatedPage }, testInfo) => {
    test.setTimeout(90_000);

    const token = await loginAndGetToken();
    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const marker = `strikes-ui-${suffix}`;
    const title = `Strike Page ${marker}`;
    const hash = `STRIKE-UI-${suffix}`;
    const originalConfig = await api.queueCleaner.getJsonConfig();
    let instanceId: string | undefined;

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
        name: `strikes-ui-${suffix}`,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: `strikes-ui-key-${suffix}`,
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
            id: 6501,
            title,
            downloadId: hash,
            seriesId: 720,
            episodeId: 721,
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
      await expect.poll(async () => (await listStrikes({ search: marker })).length, { timeout: 20_000 }).toBe(1);

      await authenticatedPage.goto('/strikes');
      await expect(
        authenticatedPage.getByRole('heading', { name: 'Strikes', exact: true }),
      ).toBeVisible();

      const search = authenticatedPage.getByRole('searchbox', { name: 'Search by title or hash...' });
      await search.fill(marker);
      await search.press('Tab');

      const row = authenticatedPage.locator('.strike-row').filter({ hasText: title });
      await expect(row).toHaveCount(1);
      await expect(row.locator('.strike-row__title')).toHaveText(title);

      const noMatch = `no-such-strike-${suffix}`;
      const filtered = authenticatedPage.waitForResponse((response) => {
        const url = new URL(response.url());
        return url.pathname === '/api/strikes' && url.searchParams.get('search') === noMatch;
      });
      await search.fill(noMatch);
      await search.press('Tab');
      expect((await filtered).status()).toBe(200);

      await expect(row).toHaveCount(0);
      await expect(
        authenticatedPage.locator('app-empty-state').filter({ hasText: 'No strikes' }),
      ).toBeVisible();
    } finally {
      await runCleanup(testInfo, [
        () => requireOk(api.queueCleaner.updateConfig(originalConfig), 'restore Queue Cleaner'),
        async () => {
          if (instanceId) {
            await requireOk(api.arr.deleteInstance('sonarr', instanceId), 'delete Sonarr instance', true);
          }
        },
        async () => {
          for (const item of await listStrikes({ search: marker })) {
            await requireOk(api.strikes.delete(item.downloadItemId), 'delete strike', true);
          }
        },
      ]);
    }
  });
});
