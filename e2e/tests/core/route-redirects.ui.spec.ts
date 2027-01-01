import type { Route } from '@playwright/test';
import { test, expect } from '../fixtures/base';

interface RedirectCase {
  from: string;
  to: RegExp;
  heading: string;
}

// Mirrors the redirect entries in code/frontend/src/app/app.routes.ts.
const REDIRECTS: RedirectCase[] = [
  { from: '/', to: /\/dashboard$/, heading: 'Dashboard' },
  { from: '/cf-scores', to: /\/seeker-stats$/, heading: 'Seeker Stats' },
  { from: '/search-stats', to: /\/seeker-stats$/, heading: 'Seeker Stats' },
  { from: '/settings/arr/sonarr', to: /\/settings\/arr#sonarr$/, heading: 'Media Managers' },
  { from: '/settings/arr/radarr', to: /\/settings\/arr#radarr$/, heading: 'Media Managers' },
  { from: '/settings/arr/lazylibrarian', to: /\/settings\/arr#lazylibrarian$/, heading: 'Media Managers' },
  { from: '/not-a-known-route', to: /\/dashboard$/, heading: 'Dashboard' },
];

test.describe('Core: route redirects', () => {
  for (const redirect of REDIRECTS) {
    test(`${redirect.from} redirects to ${redirect.to.source}`, async ({ authenticatedPage }) => {
      await authenticatedPage.goto(redirect.from);
      await expect(authenticatedPage).toHaveURL(redirect.to);
      await expect(
        authenticatedPage.getByRole('heading', { name: redirect.heading, exact: true }),
      ).toBeVisible();
    });
  }
});

test.describe('Core: seeker stats tabs', () => {
  test('Back and Forward switch the tabs', async ({ page, authenticatedPage }) => {
    const emptyPage = { items: [], page: 1, pageSize: 50, totalCount: 0, totalPages: 1 };
    const json = (route: Route, body: unknown) => route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(body),
    });
    await page.route(/\/api\/seeker\/search-stats\/summary/, (route) => json(route, {
      totalSearchesAllTime: 0,
      searchesLast7Days: 0,
      searchesLast30Days: 0,
      uniqueItemsSearched: 0,
      pendingReplacementSearches: 0,
      enabledInstances: 0,
      perInstanceStats: [],
    }));
    await page.route(/\/api\/seeker\/search-stats\/events/, (route) => json(route, emptyPage));
    await page.route(/\/api\/seeker\/cf-scores(\/|\?|$)/, (route) => {
      const path = new URL(route.request().url()).pathname;
      if (path.endsWith('/stats')) {
        return json(route, {
          totalTracked: 0,
          belowCutoff: 0,
          atOrAboveCutoff: 0,
          monitored: 0,
          unmonitored: 0,
          recentUpgrades: 0,
          perInstanceStats: [],
        });
      }
      if (path.endsWith('/instances')) {
        return json(route, { instances: [] });
      }
      return json(route, emptyPage);
    });

    await authenticatedPage.goto('/seeker-stats');
    const searches = authenticatedPage.getByRole('tab', { name: 'Searches', exact: true });
    const quality = authenticatedPage.getByRole('tab', { name: 'Quality Scores', exact: true });
    await expect(searches).toHaveAttribute('aria-selected', 'true');

    await quality.click();
    await expect(quality).toHaveAttribute('aria-selected', 'true');
    await expect(authenticatedPage).toHaveURL(/\/seeker-stats\?tab=quality$/);
    await expect(authenticatedPage.locator('app-quality-tab')).toBeVisible();

    await authenticatedPage.goBack();
    await expect(searches).toHaveAttribute('aria-selected', 'true');
    await expect(authenticatedPage.locator('app-searches-tab')).toBeVisible();

    await authenticatedPage.goForward();
    await expect(quality).toHaveAttribute('aria-selected', 'true');
    await expect(authenticatedPage.locator('app-quality-tab')).toBeVisible();
  });
});
