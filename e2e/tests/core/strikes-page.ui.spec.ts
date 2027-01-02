import { randomUUID } from 'node:crypto';
import type { Route } from '@playwright/test';
import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { requireOk, runCleanup } from '../helpers/download-cleaner';
import { ArrStubs } from '../helpers/mocks';
import { configureQuietQueueCleaner } from '../helpers/queue-check';

interface StrikeItem {
  downloadItemId: string;
  title: string;
}

function mockStrike(index: number, title = `Strike Item ${index}`): Record<string, unknown> {
  return {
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
  };
}

test.describe('Core: strikes page', () => {
  test('Space opens a strike row without scrolling the page', async ({ authenticatedPage }) => {
    const items = Array.from({ length: 30 }, (_, index) => ({
      downloadItemId: `space-row-${index}`,
      downloadId: `space-hash-${index}`,
      title: `Space Row ${index}`,
      isMarkedForRemoval: false,
      isRemoved: false,
      isReturning: false,
      hasDryRunStrikes: false,
      totalStrikes: 1,
      strikesByType: { Stalled: 1 },
      latestStrikeAt: '2026-07-30T12:00:00Z',
      firstStrikeAt: '2026-07-30T10:00:00Z',
      strikes: [],
    }));
    const json = (route: Route, body: unknown) => route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(body),
    });
    await authenticatedPage.route(/\/api\/strikes\?/, (route) => json(route, {
      items,
      page: 1,
      pageSize: 50,
      totalCount: items.length,
      totalPages: 1,
    }));
    await authenticatedPage.route('**/api/strikes/types', (route) => json(route, ['Stalled']));
    await authenticatedPage.setViewportSize({ width: 1280, height: 480 });
    await authenticatedPage.goto('/strikes');

    await expect(authenticatedPage.locator('.strike-row')).toHaveCount(items.length);
    const content = authenticatedPage.locator('.shell__content');
    await expect.poll(() => content.evaluate((el) => el.scrollHeight > el.clientHeight)).toBe(true);

    await authenticatedPage.addStyleTag({ content: '.shell__content { scroll-behavior: auto !important; }' });
    const row = authenticatedPage.locator('.strike-row__main').first();
    await row.focus();
    const scrollBefore = await authenticatedPage.evaluate(() => ({
      windowY: window.scrollY,
      contentTop: document.querySelector('.shell__content')?.scrollTop ?? 0,
    }));

    await authenticatedPage.keyboard.press('Space');

    await expect(authenticatedPage.locator('.strike-row--expanded')).toHaveCount(1);
    await authenticatedPage.evaluate(() => new Promise<void>((resolve) => {
      requestAnimationFrame(() => requestAnimationFrame(() => resolve()));
    }));
    expect(await authenticatedPage.evaluate(() => ({
      windowY: window.scrollY,
      contentTop: document.querySelector('.shell__content')?.scrollTop ?? 0,
    }))).toEqual(scrollBefore);
  });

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
    const items = Array.from({ length: 51 }, (_, index) => mockStrike(index + 1));
    const target = mockStrike(99, 'Target Strike');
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
    await expect(authenticatedPage.locator('.strike-row__title').filter({ hasText: /^\s*Strike Item 1\s*$/ })).toBeVisible();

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

  test('deleting the only row of the last page shows the page before it', async ({ authenticatedPage }) => {
    const items = Array.from({ length: 51 }, (_, index) => mockStrike(index + 1));
    let deleted = false;
    const pagesAfterDelete: number[] = [];

    await authenticatedPage.route('**/api/strikes/types', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify([]) }),
    );
    await authenticatedPage.route(/\/api\/strikes\/[^/?]+$/, (route) => {
      if (route.request().method() !== 'DELETE') {
        return route.fallback();
      }
      deleted = true;
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({}) });
    });
    await authenticatedPage.route(/\/api\/strikes\?/, (route) => {
      const url = new URL(route.request().url());
      const page = Number(url.searchParams.get('page') ?? '1');
      if (deleted) {
        pagesAfterDelete.push(page);
      }
      const serverItems = deleted ? items.slice(0, 50) : items;
      const totalCount = serverItems.length;
      const pageItems = serverItems.slice((page - 1) * 50, page * 50);
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          items: pageItems,
          page,
          pageSize: 50,
          totalCount,
          totalPages: Math.ceil(totalCount / 50),
        }),
      });
    });

    await authenticatedPage.goto('/strikes');
    await expect(authenticatedPage.locator('.strike-row__title').filter({ hasText: /^\s*Strike Item 1\s*$/ })).toBeVisible();

    await authenticatedPage.getByRole('button', { name: 'Next', exact: true }).click();
    await expect(authenticatedPage.locator('.strike-row__title').filter({ hasText: 'Strike Item 51' })).toBeVisible();

    const emptied = authenticatedPage.waitForResponse((response) => {
      const url = new URL(response.url());
      return deleted && response.request().method() === 'GET'
        && url.pathname === '/api/strikes' && url.searchParams.get('page') === '2';
    });
    const reloaded = authenticatedPage.waitForResponse((response) => {
      const url = new URL(response.url());
      return deleted && response.request().method() === 'GET'
        && url.pathname === '/api/strikes' && url.searchParams.get('page') === '1';
    });
    await authenticatedPage.locator('.strike-row__delete').click();
    await authenticatedPage.getByRole('alertdialog').getByRole('button', { name: 'Delete' }).click();
    expect((await emptied).status()).toBe(200);
    expect((await reloaded).status()).toBe(200);

    await expect(authenticatedPage.locator('.strike-row__title').filter({ hasText: /^\s*Strike Item 1\s*$/ })).toBeVisible();
    await expect(authenticatedPage.locator('.strike-row__title').filter({ hasText: 'Strike Item 51' })).toHaveCount(0);
    expect(pagesAfterDelete.slice(0, 2)).toEqual([2, 1]);
  });

  test('deletes a dashboard strike on the strikes page and removes it from the dashboard', async ({ api, mocks, authenticatedPage }, testInfo) => {
    test.setTimeout(90_000);

    const token = await loginAndGetToken();
    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const marker = `strike-dashboard-${suffix}`;
    const title = `Dashboard Strike ${marker}`;
    const hash = `STRIKE-DASH-${suffix}`;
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
        name: `strike-dash-${suffix}`,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: `strike-dash-key-${suffix}`,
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
            id: 6601,
            title,
            downloadId: hash,
            seriesId: 730,
            episodeId: 731,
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

      await authenticatedPage.goto('/dashboard');
      await expect(authenticatedPage.getByRole('heading', { name: 'Dashboard', exact: true })).toBeVisible();
      const dashboardStrikes = authenticatedPage.locator('.dashboard-row').filter({ hasText: 'Recent Strikes' });
      await expect(dashboardStrikes.locator('.timeline__message').filter({ hasText: title })).toBeVisible();

      await authenticatedPage.getByRole('link', { name: 'Strikes', exact: true }).click();
      await expect(authenticatedPage.getByRole('heading', { name: 'Strikes', exact: true })).toBeVisible();

      const row = authenticatedPage.locator('.strike-row').filter({ hasText: title });
      await expect(row).toHaveCount(1);
      const deleted = authenticatedPage.waitForResponse((response) => {
        const url = new URL(response.url());
        return response.request().method() === 'DELETE' && url.pathname.startsWith('/api/strikes/');
      });
      await row.locator('.strike-row__delete').click();
      await authenticatedPage.getByRole('alertdialog').getByRole('button', { name: 'Delete' }).click();
      expect((await deleted).status()).toBe(204);

      await authenticatedPage.getByRole('link', { name: 'Dashboard', exact: true }).click();
      await expect(authenticatedPage).toHaveURL(/\/dashboard$/, { timeout: 10_000 });
      await expect(authenticatedPage.getByRole('heading', { name: 'Dashboard', exact: true })).toBeVisible();
      const dashboardStrikesAfter = authenticatedPage.locator('.dashboard-row').filter({ hasText: 'Recent Strikes' });
      await expect(dashboardStrikesAfter.locator('.timeline__message').filter({ hasText: title })).toHaveCount(0);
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
