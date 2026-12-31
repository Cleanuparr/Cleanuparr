import { randomUUID } from 'node:crypto';
import { test, expect } from '../fixtures/base';
import {
  arrangeSearchableInstance,
  teardownSearchableInstances,
  triggerSeekerAndWait,
  waitForSearchEvent,
} from '../helpers/seeker-fast';

test.describe('Seeker: stats page', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('shows a search row, hides it with the search filter and shows the empty state', async ({ api, mocks, authenticatedPage }) => {
    test.setTimeout(90_000);
    const marker = `seeker-stats-ui-${randomUUID().slice(0, 8)}`;
    const title = `Stats Page Movie ${marker}`;

    const instanceId = await arrangeSearchableInstance(api, mocks, title, []);
    await triggerSeekerAndWait(api);
    await waitForSearchEvent(api, instanceId, title);

    await authenticatedPage.goto('/seeker-stats');
    await expect(
      authenticatedPage.getByRole('heading', { name: 'Seeker Stats', exact: true }),
    ).toBeVisible();

    const search = authenticatedPage.getByRole('searchbox', { name: 'Search by title...' });
    await search.fill(marker);
    await search.press('Enter');

    const row = authenticatedPage.locator('.list-row').filter({ hasText: title });
    await expect(row).toHaveCount(1);
    await expect(row.locator('.list-row__title')).toContainText(title);

    const noMatch = `no-such-search-${randomUUID().slice(0, 8)}`;
    const filtered = authenticatedPage.waitForResponse((response) => {
      const url = new URL(response.url());
      return url.pathname === '/api/seeker/search-stats/events' && url.searchParams.get('search') === noMatch;
    });
    await search.fill(noMatch);
    await search.press('Enter');
    expect((await filtered).status()).toBe(200);

    await expect(row).toHaveCount(0);
    await expect(
      authenticatedPage.locator('app-empty-state').filter({ hasText: 'No search events' }),
    ).toBeVisible();
  });
});
