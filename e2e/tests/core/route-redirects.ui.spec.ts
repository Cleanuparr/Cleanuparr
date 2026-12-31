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
