import { randomUUID } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import type { Route } from '@playwright/test';
import { test, expect } from '../fixtures/base';

function inlineJson(route: Route, data: unknown, status = 200): Promise<void> {
  return route.fulfill({
    status,
    contentType: 'application/json',
    body: JSON.stringify(data),
  });
}

test.describe('Core: events page', () => {
  test('shows an event row, filters it out and renders the empty state', async ({ api, authenticatedPage }) => {
    const marker = `events-ui-${Date.now()}-${randomUUID().slice(0, 8)}`;
    const created = await api.arr.createInstance('radarr', {
      name: marker,
      url: 'http://localhost:1',
      apiKey: `events-ui-key-${marker}`,
      version: 3,
      enabled: true,
    });
    expect(created.status).toBeLessThan(300);
    const instance = await created.json();

    try {
      const check = await api.health.checkAll();
      expect(check.status).toBe(200);

      await expect
        .poll(
          async () => {
            const body = await (await api.events.list({ search: marker, pageSize: 50 })).json();
            const items: Array<{ eventType: string; message: string }> = body.items ?? [];
            return items.some(
              (item) => item.eventType === 'ArrUnreachable' && item.message.includes(marker),
            );
          },
          { timeout: 15_000 },
        )
        .toBe(true);

      await authenticatedPage.goto('/events');
      await expect(
        authenticatedPage.getByRole('heading', { name: 'Events', exact: true }),
      ).toBeVisible();

      const search = authenticatedPage.getByRole('searchbox', { name: 'Search events...' });
      await search.fill(marker);
      await search.press('Enter');

      const row = authenticatedPage.locator('.event-row').filter({ hasText: marker });
      await expect(row).toHaveCount(1);
      await expect(row.locator('.event-row__message')).toContainText(marker);

      const severity = authenticatedPage.locator('app-select').filter({ hasText: 'All Severities' });
      await severity.getByRole('combobox').click();
      const filtered = authenticatedPage.waitForResponse((response) => {
        const url = new URL(response.url());
        return url.pathname === '/api/events' && url.searchParams.get('severity') === 'Information';
      });
      await authenticatedPage.getByRole('option', { name: 'Information', exact: true }).click();
      expect((await filtered).status()).toBe(200);

      await expect(row).toHaveCount(0);
      await expect(
        authenticatedPage.locator('app-empty-state').filter({ hasText: 'No events' }),
      ).toBeVisible();
    } finally {
      await api.arr.deleteInstance('radarr', instance.id).catch(() => undefined);
    }
  });

  test('downloads the events csv with commas and quotes inside their columns', async ({ authenticatedPage }) => {
    const event = {
      id: 'e2e-csv-event',
      timestamp: '2026-07-30T12:00:00Z',
      eventType: 'StalledStrike',
      message: 'Stalled, "quoted" release',
      severity: 'Warning',
      isDryRun: false,
      itemTitle: '=Some "quoted", release',
      itemHash: 'hash-1',
      trackingId: 'track-1',
      jobRunId: 'run-csv',
      instanceType: 'Sonarr',
      instanceUrl: 'http://sonarr.local:8989/, "main"',
      downloadClientType: 'qBittorrent',
      downloadClientName: 'Seed, "box"',
    };
    await authenticatedPage.route(/\/api\/events(\/|\?|$)/, (route) => {
      const path = new URL(route.request().url()).pathname;
      if (path === '/api/events') {
        return inlineJson(route, {
          items: [event],
          page: 1,
          pageSize: 50,
          totalCount: 1,
          totalPages: 1,
        });
      }
      if (path === '/api/events/severities') {
        return inlineJson(route, ['Warning']);
      }
      if (path === '/api/events/types') {
        return inlineJson(route, ['StalledStrike']);
      }
      if (path === '/api/events/timeline') {
        return inlineJson(route, { types: [], buckets: [] });
      }
      return route.continue();
    });

    await authenticatedPage.goto('/events');
    await expect(authenticatedPage.locator('.event-row').filter({ hasText: 'Stalled, "quoted" release' })).toBeVisible();

    await authenticatedPage.getByRole('button', { name: /Export/ }).click();
    const downloadPromise = authenticatedPage.waitForEvent('download');
    await authenticatedPage.getByRole('button', { name: 'CSV', exact: true }).click();
    const download = await downloadPromise;

    expect(download.suggestedFilename()).toBe('cleanuparr-events.csv');
    const path = await download.path();
    expect(path).not.toBeNull();
    const content = await readFile(path!, 'utf8');
    const lines = content.split('\n');
    expect(lines).toHaveLength(2);
    expect(lines[0]).toBe(
      '"Timestamp","Severity","EventType","Message","Item","Hash","TrackingId","JobRunId","InstanceType","InstanceUrl","DownloadClientType","DownloadClientName"',
    );
    expect(lines[1]).toBe(
      '"2026-07-30T12:00:00Z","Warning","StalledStrike","Stalled, ""quoted"" release","\'=Some ""quoted"", release","hash-1","track-1","run-csv","Sonarr","http://sonarr.local:8989/, ""main""","qBittorrent","Seed, ""box"""',
    );
  });
});
