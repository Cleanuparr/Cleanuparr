import { test, expect } from '../fixtures/base';
import { textInput } from '../helpers/ui';

const ERROR_DESCRIPTION = 'The server returned an error. Check the connection and try again.';

const STRIKE_PAGE = {
  items: [
    {
      downloadItemId: 'pw-item-1',
      downloadId: 'hash-pw-1',
      title: 'PW Strike Item',
      isMarkedForRemoval: false,
      isRemoved: false,
      isReturning: false,
      hasDryRunStrikes: false,
      totalStrikes: 2,
      strikesByType: { Stalled: 2 },
      latestStrikeAt: '2026-07-30T12:00:00Z',
      firstStrikeAt: '2026-07-30T10:00:00Z',
      strikes: [],
    },
  ],
  page: 1,
  pageSize: 50,
  totalCount: 1,
  totalPages: 1,
};

const QUALITY_PAGE = {
  items: [
    {
      id: 'pw-score-1',
      arrInstanceId: 'sonarr-pw',
      externalItemId: 1,
      episodeId: 0,
      itemType: 'Sonarr',
      title: 'PW Score Item',
      fileId: 1,
      currentScore: 120,
      cutoffScore: 200,
      qualityProfileName: 'HD-1080p',
      isBelowCutoff: true,
      isMonitored: true,
      lastSyncedAt: '2026-07-30T10:00:00Z',
      lastUpgradedAt: null,
    },
  ],
  page: 1,
  pageSize: 50,
  totalCount: 1,
  totalPages: 1,
};

const EMPTY_SUMMARY = {
  totalTracked: 0,
  belowCutoff: 0,
  atOrAboveCutoff: 0,
  monitored: 0,
  unmonitored: 0,
  recentUpgrades: 0,
  perInstanceStats: [],
};

test.describe('Page messages', () => {
  test('strikes shows a load error and loads the list after Retry', async ({ authenticatedPage }) => {
    let fail = true;
    await authenticatedPage.route(/\/api\/strikes\?/, (route) => {
      if (fail) {
        return route.fulfill({
          status: 500,
          contentType: 'application/json',
          body: JSON.stringify({ title: 'Server error' }),
        });
      }
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify(STRIKE_PAGE),
      });
    });

    await authenticatedPage.goto('/strikes');

    const errorState = authenticatedPage.locator('app-empty-state');
    await expect(errorState.getByRole('heading', { name: 'Could not load strikes' })).toBeVisible();
    await expect(errorState.getByText(ERROR_DESCRIPTION)).toBeVisible();
    await expect(errorState.getByRole('button', { name: 'Retry' })).toBeVisible();
    await expect(authenticatedPage.getByRole('heading', { name: 'No strikes' })).toHaveCount(0);
    await expect(authenticatedPage.locator('.strike-count')).toHaveCount(0);
    await expect(authenticatedPage.locator('app-paginator')).toHaveCount(0);

    fail = false;
    await errorState.getByRole('button', { name: 'Retry' }).click();

    await expect(authenticatedPage.getByRole('heading', { name: 'Could not load strikes' })).toHaveCount(0);
    await expect(authenticatedPage.locator('.strike-row__title').filter({ hasText: 'PW Strike Item' })).toBeVisible();
    await expect(authenticatedPage.locator('.strike-count')).toContainText('download items with strikes');
    await expect(authenticatedPage.locator('app-paginator')).toBeVisible();
  });

  test('strikes reloads the failed strike types when Retry recovers the page', async ({ authenticatedPage }) => {
    let fail = true;
    const serverError = {
      status: 500,
      contentType: 'application/json',
      body: JSON.stringify({ title: 'Server error' }),
    };
    await authenticatedPage.route(/\/api\/strikes\?/, (route) => {
      if (fail) {
        return route.fulfill(serverError);
      }
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify(STRIKE_PAGE),
      });
    });
    await authenticatedPage.route('**/api/strikes/types', (route) => {
      if (fail) {
        return route.fulfill(serverError);
      }
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify(['Stalled']),
      });
    });

    await authenticatedPage.goto('/strikes');

    const errorState = authenticatedPage.locator('app-empty-state');
    await expect(errorState.getByRole('heading', { name: 'Could not load strikes' })).toBeVisible();

    fail = false;
    await errorState.getByRole('button', { name: 'Retry' }).click();

    await expect(authenticatedPage.getByRole('heading', { name: 'Could not load strikes' })).toHaveCount(0);
    const typeSelect = authenticatedPage.locator('app-select').filter({ hasText: 'All Types' });
    await typeSelect.getByRole('combobox').click();
    await expect(typeSelect.getByRole('option', { name: 'Stalled', exact: true })).toBeVisible();
  });

  test('quality scores shows a load error and loads the list after Retry', async ({ authenticatedPage }) => {
    let fail = true;
    await authenticatedPage.route(/\/api\/seeker\/cf-scores\?/, (route) => {
      if (fail) {
        return route.fulfill({
          status: 500,
          contentType: 'application/json',
          body: JSON.stringify({ title: 'Server error' }),
        });
      }
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify(QUALITY_PAGE),
      });
    });
    await authenticatedPage.route('**/api/seeker/cf-scores/stats', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(EMPTY_SUMMARY) }),
    );
    await authenticatedPage.route('**/api/seeker/cf-scores/instances', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ instances: [] }) }),
    );

    await authenticatedPage.goto('/seeker-stats?tab=quality');

    const errorState = authenticatedPage.locator('app-empty-state');
    await expect(errorState.getByRole('heading', { name: 'Could not load quality scores' })).toBeVisible();
    await expect(errorState.getByText(ERROR_DESCRIPTION)).toBeVisible();
    await expect(errorState.getByRole('button', { name: 'Retry' })).toBeVisible();
    await expect(authenticatedPage.getByRole('heading', { name: 'No scores tracked' })).toHaveCount(0);
    await expect(authenticatedPage.locator('app-paginator')).toHaveCount(0);

    fail = false;
    await errorState.getByRole('button', { name: 'Retry' }).click();

    await expect(authenticatedPage.getByRole('heading', { name: 'Could not load quality scores' })).toHaveCount(0);
    await expect(authenticatedPage.locator('.score-row__title').filter({ hasText: 'PW Score Item' })).toBeVisible();
  });

  test('quality scores stops loading the history of a row that a search hides', async ({ authenticatedPage }) => {
    let historyRequests = 0;
    let listRequests = 0;
    await authenticatedPage.route(/\/api\/seeker\/cf-scores\?/, (route) => {
      listRequests++;
      const hidden = new URL(route.request().url()).searchParams.has('search');
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify(hidden ? { ...QUALITY_PAGE, items: [], totalCount: 0, totalPages: 0 } : QUALITY_PAGE),
      });
    });
    await authenticatedPage.route('**/api/seeker/cf-scores/stats', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(EMPTY_SUMMARY) }),
    );
    await authenticatedPage.route('**/api/seeker/cf-scores/instances', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ instances: [] }) }),
    );
    await authenticatedPage.route('**/api/seeker/cf-scores/*/*/history?*', (route) => {
      historyRequests++;
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ entries: [] }) });
    });

    await authenticatedPage.goto('/seeker-stats?tab=quality');
    const row = authenticatedPage.locator('.score-row').filter({ hasText: 'PW Score Item' });
    await row.locator('.score-row__title').click();
    await expect.poll(() => historyRequests).toBe(1);

    const search = authenticatedPage.getByRole('searchbox');
    await search.fill('nothing');
    await search.press('Enter');
    await expect(row).toHaveCount(0);

    const listRequestsBefore = listRequests;
    await authenticatedPage.getByRole('button', { name: 'Refresh', exact: true }).click();
    await expect.poll(() => listRequests).toBe(listRequestsBefore + 1);

    await search.fill('');
    await search.press('Enter');
    await expect(row).toBeVisible();
    await expect(row).not.toHaveClass(/score-row--expanded/);
    expect(historyRequests).toBe(1);
  });

  test('Telegram modal shows errors only after blur and starts clean on reopen', async ({ authenticatedPage }) => {
    await authenticatedPage.route('**/api/configuration/notification_providers', (route) => {
      if (route.request().method() !== 'GET') {
        return route.fallback();
      }
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({ providers: [] }),
      });
    });
    await authenticatedPage.goto('/settings/notifications');

    const openTelegram = async () => {
      await authenticatedPage.getByRole('button', { name: 'Add Provider' }).click();
      const selection = authenticatedPage.getByRole('dialog', { name: 'Add Notification Provider' });
      await expect(selection).toBeVisible();
      await selection.locator('button.provider-card').filter({ hasText: 'Telegram' }).click();
      const modal = authenticatedPage.getByRole('dialog', { name: 'Add Telegram Provider' });
      await expect(modal).toBeVisible();
      return modal;
    };

    const modal = await openTelegram();
    const save = modal.getByRole('button', { name: 'Save', exact: true });
    const testButton = modal.getByRole('button', { name: 'Test', exact: true });

    await expect(modal.locator('.input-error')).toHaveCount(0);
    await expect(save).toBeDisabled();
    await expect(testButton).toBeDisabled();

    const botToken = textInput(modal, 'Bot Token');
    await botToken.focus();
    await textInput(modal, 'Name').focus();

    await expect(modal.getByText('Bot token is required')).toBeVisible();
    await expect(modal.getByText('Chat ID is required')).toHaveCount(0);
    await expect(save).toBeDisabled();
    await expect(testButton).toBeDisabled();

    await modal.getByRole('button', { name: 'Close' }).click();
    await expect(modal).toBeHidden();

    const reopened = await openTelegram();
    await expect(reopened.locator('.input-error')).toHaveCount(0);
    await expect(reopened.getByRole('button', { name: 'Save', exact: true })).toBeDisabled();
  });

  test('events shows the unfiltered empty state and the filtered one once a filter is set', async ({ authenticatedPage }) => {
    const emptyPage = { items: [], page: 1, pageSize: 50, totalCount: 0, totalPages: 0 };
    await authenticatedPage.route(/\/api\/events\?/, (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(emptyPage) }),
    );
    await authenticatedPage.route('**/api/events/timeline**', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ types: [], buckets: [] }) }),
    );
    await authenticatedPage.route('**/api/events/types', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify([]) }),
    );
    await authenticatedPage.route('**/api/events/severities', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify([]) }),
    );

    await authenticatedPage.goto('/events');

    const emptyState = authenticatedPage.locator('app-empty-state');
    await expect(emptyState.getByRole('heading', { name: 'No events yet' })).toBeVisible();
    await expect(emptyState.getByText('Events show up here once a job does something.')).toBeVisible();
    await expect(authenticatedPage.getByRole('heading', { name: 'No events', exact: true })).toHaveCount(0);
    await expect(authenticatedPage.getByText('No events match your current filters.')).toHaveCount(0);

    const search = authenticatedPage.getByRole('searchbox', { name: 'Search events...' });
    await search.fill('stalled');
    await search.press('Enter');

    await expect(emptyState.getByRole('heading', { name: 'No events', exact: true })).toBeVisible();
    await expect(emptyState.getByText('No events match your current filters.')).toBeVisible();
    await expect(authenticatedPage.getByRole('heading', { name: 'No events yet' })).toHaveCount(0);
  });
});
