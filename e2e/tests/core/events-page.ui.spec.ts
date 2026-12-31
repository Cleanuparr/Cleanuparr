import { randomUUID } from 'node:crypto';
import { test, expect } from '../fixtures/base';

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
});
