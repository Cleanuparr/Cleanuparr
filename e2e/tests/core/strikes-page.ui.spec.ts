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

  test('resets to page one when searching from page two', async ({ authenticatedPage }) => {
    const strike = (index: number, title = `Strike Item ${index}`): StrikeItem & Record<string, unknown> => ({
      downloadItemId: `pw-item-${index}`,
      downloadId: `hash-pw-${index}`,
      title,
      isMarkedForRemoval: false,
      isRemoved: false,
      isReturning: false,
      hasDryRunStrikes: false,
      totalStrikes: 1,
      strikesByType: { Stalled: 1 },
      latestStrikeAt: '2026-07-30T12:00:00Z',
      firstStrikeAt: '2026-07-30T12:00:00Z',
      strikes: [],
    });
    const items = Array.from({ length: 51 }, (_, index) => strike(index + 1));
    const target = strike(99, 'Target Strike');
    const requests: URL[] = [];

    await authenticatedPage.route('**/api/strikes/types', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify([]) }),
    );
    await authenticatedPage.route(/\/api\/strikes\?/, (route) => {
      const url = new URL(route.request().url());
      requests.push(url);
      if (url.searchParams.get('search') === 'Target') {
        return route.fulfill({
          status: 200,
          contentType: 'application/json',
          body: JSON.stringify({ items: [target], page: 1, pageSize: 50, totalCount: 1, totalPages: 1 }),
        });
      }
      const page = Number(url.searchParams.get('page') ?? '1');
      const pageItems = items.slice((page - 1) * 50, page * 50);
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({ items: pageItems, page, pageSize: 50, totalCount: items.length, totalPages: 2 }),
      });
    });

    await authenticatedPage.goto('/strikes');
    await expect(authenticatedPage.locator('.strike-row__title').filter({ hasText: 'Strike Item 1' })).toBeVisible();

    await authenticatedPage.getByRole('button', { name: 'Next', exact: true }).click();
    await expect(authenticatedPage.locator('.strike-row__title').filter({ hasText: 'Strike Item 51' })).toBeVisible();

    const search = authenticatedPage.getByRole('searchbox', { name: 'Search by title or hash...' });
    const searched = authenticatedPage.waitForResponse((response) => {
      const url = new URL(response.url());
      return url.pathname === '/api/strikes'
        && url.searchParams.get('search') === 'Target'
        && url.searchParams.get('page') === '1';
    });
    await search.fill('Target');
    expect((await searched).status()).toBe(200);

    await expect(authenticatedPage.locator('.strike-row__title').filter({ hasText: 'Target Strike' })).toBeVisible();
    const targetRequests = requests.filter((url) => url.searchParams.get('search') === 'Target');
    expect(targetRequests).toHaveLength(1);
    expect(targetRequests[0].searchParams.get('page')).toBe('1');
  });
});
