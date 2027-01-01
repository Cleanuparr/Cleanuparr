import { test, expect } from '../fixtures/base';
import type { Locator, Page } from '@playwright/test';

const LONG_INSTANCE_NAME =
  'A Very Long Instance Name That Forces The Chip Value To Ellipsize On Narrow Screens';

function searchInstance(instanceId: string, instanceName: string): Record<string, unknown> {
  return {
    instanceId,
    instanceName,
    instanceType: 'Radarr',
    instanceVersion: 5,
    itemsTracked: 1,
    totalSearchCount: 1,
    lastSearchedAt: null,
    lastProcessedAt: null,
    currentCycleId: 'cycle-1',
    cycleItemsSearched: 0,
    cycleItemsTotal: 1,
    cycleStartedAt: null,
    cycleItemsRemaining: 1,
    cycleCompletedAt: null,
    lastCycleStartedAt: null,
    lastCycleCompletedAt: null,
    funnel: null,
  };
}

const SUMMARY = {
  totalSearchesAllTime: 2,
  searchesLast7Days: 2,
  searchesLast30Days: 2,
  uniqueItemsSearched: 1,
  pendingReplacementSearches: 0,
  enabledInstances: 2,
  perInstanceStats: [
    searchInstance('instance-long', LONG_INSTANCE_NAME),
    searchInstance('instance-beta', 'Beta'),
  ],
};

const EVENTS = {
  items: [
    {
      id: 'event-1',
      timestamp: '2026-12-31T10:00:00Z',
      arrInstanceId: 'instance-beta',
      instanceType: 'Radarr',
      itemTitle: 'Filter Chips Movie',
      searchType: 'Proactive',
      searchReason: null,
      searchStatus: 'Completed',
      completedAt: '2026-12-31T10:01:00Z',
      grabbedItems: null,
      cycleId: 'cycle-1',
      isDryRun: false,
      contentKind: null,
    },
  ],
  page: 1,
  pageSize: 50,
  totalCount: 1,
  totalPages: 1,
};

async function mockSeekerStats(page: Page): Promise<URLSearchParams[]> {
  const eventQueries: URLSearchParams[] = [];
  await page.route('**/api/seeker/**', async (route) => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/seeker/search-stats/summary') {
      await route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify(SUMMARY),
      });
      return;
    }
    if (url.pathname === '/api/seeker/search-stats/events') {
      eventQueries.push(url.searchParams);
      await route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify(EVENTS),
      });
      return;
    }
    await route.continue();
  });
  return eventQueries;
}

async function openFilterDrawer(page: Page): Promise<Locator> {
  await page.locator('.toolbar__actions').getByRole('button', { name: /^Filters/ }).click();
  const drawer = page.getByRole('dialog', { name: 'Filter searches' });
  await expect(drawer).toBeVisible();
  return drawer;
}

function filterGroup(drawer: Locator, label: string): Locator {
  return drawer.locator('.filter-group').filter({ hasText: new RegExp(`^\\s*${label}`) });
}

async function chooseSelect(drawer: Locator, label: string, option: string): Promise<void> {
  await filterGroup(drawer, label).getByRole('combobox').click();
  await drawer.getByRole('option', { name: option, exact: true }).click();
}

async function toggleStatus(drawer: Locator, label: string): Promise<void> {
  await filterGroup(drawer, 'Status').getByRole('button', { name: label, exact: true }).click();
}

async function applyFilters(drawer: Locator): Promise<void> {
  await drawer.getByRole('button', { name: 'Apply', exact: true }).click();
  await expect(drawer).toBeHidden();
}

test.describe('Seeker stats: active filter chips', () => {
  test('shows chips for applied filters, removes one by mouse and one by keyboard, and clears all', async ({ authenticatedPage: page }) => {
    const queries = await mockSeekerStats(page);
    await page.goto('/seeker-stats');
    await expect(page.getByRole('heading', { name: 'Seeker Stats', exact: true })).toBeVisible();

    let drawer = await openFilterDrawer(page);
    await chooseSelect(drawer, 'Instance', 'Beta');
    await toggleStatus(drawer, 'Completed');
    await toggleStatus(drawer, 'Failed');
    await applyFilters(drawer);

    const row = page.getByRole('list', { name: 'Active filters' });
    await expect(row).toBeVisible();
    const chips = row.locator('.filter-chip');
    await expect(chips).toHaveCount(2);
    await expect(chips.nth(0).locator('.filter-chip__name')).toHaveText('Instance:');
    await expect(chips.nth(0).locator('.filter-chip__value')).toHaveText('Beta');
    await expect(chips.nth(1).locator('.filter-chip__name')).toHaveText('Status:');
    await expect(chips.nth(1).locator('.filter-chip__value')).toHaveText('Completed, Failed');
    const badge = page.locator('.toolbar__actions app-badge');
    await expect(badge).toHaveText('2');
    await expect.poll(() => queries.at(-1)?.get('instanceId') ?? null).toBe('instance-beta');
    await expect.poll(() => queries.at(-1)?.getAll('searchStatus') ?? []).toEqual(['Completed', 'Failed']);

    const statusRemove = row.getByRole('button', { name: 'Remove filter: Status, Completed, Failed', exact: true });
    await row.getByRole('button', { name: 'Remove filter: Instance, Beta', exact: true }).click();
    await expect(chips).toHaveCount(1);
    await expect(statusRemove).toBeFocused();
    await expect(badge).toHaveText('1');
    await expect.poll(() => queries.at(-1)?.has('instanceId') ?? true).toBe(false);
    await expect.poll(() => queries.at(-1)?.getAll('searchStatus') ?? []).toEqual(['Completed', 'Failed']);

    await page.keyboard.press('Enter');
    await expect(row).toHaveCount(0);
    await expect(
      page.locator('.toolbar__actions').getByRole('button', { name: /^Filters/ }),
    ).toBeFocused();
    await expect(badge).toHaveCount(0);
    await expect.poll(() => queries.at(-1)?.has('searchStatus') ?? true).toBe(false);
    await expect.poll(() => queries.at(-1)?.get('page') ?? null).toBe('1');

    drawer = await openFilterDrawer(page);
    await chooseSelect(drawer, 'Instance', 'Beta');
    await toggleStatus(drawer, 'Completed');
    await applyFilters(drawer);
    await expect(row).toBeVisible();
    await expect(chips).toHaveCount(2);

    await row.getByRole('button', { name: 'Clear all' }).click();
    await expect(row).toHaveCount(0);
    await expect(page.locator('.toolbar__actions').getByRole('button', { name: /^Filters/ })).toBeFocused();
    await expect(badge).toHaveCount(0);
    await expect.poll(() => queries.at(-1)?.has('instanceId') ?? true).toBe(false);
    await expect.poll(() => queries.at(-1)?.has('searchStatus') ?? true).toBe(false);
    await expect.poll(() => queries.at(-1)?.get('page') ?? null).toBe('1');
  });

  test('wraps chips without sideways scroll or overlap on a narrow screen', async ({ authenticatedPage: page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await mockSeekerStats(page);
    await page.goto('/seeker-stats');
    await expect(page.getByRole('heading', { name: 'Seeker Stats', exact: true })).toBeVisible();

    const drawer = await openFilterDrawer(page);
    await chooseSelect(drawer, 'Instance', LONG_INSTANCE_NAME);
    await chooseSelect(drawer, 'Cycle', 'Current Cycle');
    await toggleStatus(drawer, 'Completed');
    await toggleStatus(drawer, 'Failed');
    await chooseSelect(drawer, 'Search type', 'Proactive');
    await chooseSelect(drawer, 'Search reason', 'Missing');
    await chooseSelect(drawer, 'Content kind', 'Anime');
    await chooseSelect(drawer, 'Grabbed', 'Yes');
    await applyFilters(drawer);

    const row = page.getByRole('list', { name: 'Active filters' });
    await expect(row).toBeVisible();
    await expect(row.locator('.filter-chip')).toHaveCount(7);
    await expect(page.locator('.list')).toBeVisible();
    await expect(page.locator('.list-row')).toHaveCount(1);

    const tops = await row.locator('.filter-chip').evaluateAll((elements) =>
      elements.map((element) => Math.round(element.getBoundingClientRect().top)),
    );
    expect(new Set(tops).size).toBeGreaterThan(1);

    const valueMetrics = await row.locator('.filter-chip__value').first().evaluate((element) => {
      const styles = getComputedStyle(element);
      return {
        ellipsis: styles.textOverflow === 'ellipsis',
        nowrap: styles.whiteSpace === 'nowrap',
        clipped: element.scrollWidth > element.clientWidth,
      };
    });
    expect(valueMetrics).toEqual({ ellipsis: true, nowrap: true, clipped: true });

    const rowWidth = await row.evaluate((element) => ({
      hidden: element.scrollWidth - element.clientWidth,
      total: element.getBoundingClientRect().width,
    }));
    expect(rowWidth.hidden).toBeLessThanOrEqual(0);
    expect(rowWidth.total).toBeLessThanOrEqual(390);

    const toolbar = await page.locator('.toolbar:has(.toolbar__filters)').boundingBox();
    const rowBox = await row.boundingBox();
    const list = await page.locator('.list').boundingBox();
    expect(toolbar).not.toBeNull();
    expect(rowBox).not.toBeNull();
    expect(list).not.toBeNull();
    if (!toolbar || !rowBox || !list) {
      throw new Error('missing layout boxes');
    }
    expect(rowBox.y).toBeGreaterThanOrEqual(toolbar.y + toolbar.height);
    expect(rowBox.y + rowBox.height).toBeLessThanOrEqual(list.y);
    expect(await row.evaluate((element) => element.closest('.toolbar') === null)).toBe(true);
  });
});

test.describe('Seeker stats: active filter chips on a touch screen', () => {
  test.use({ hasTouch: true, isMobile: true, viewport: { width: 390, height: 844 } });

  test('gives every remove button its own 44px target', async ({ authenticatedPage: page }) => {
    await mockSeekerStats(page);
    await page.goto('/seeker-stats');
    await expect(page.getByRole('heading', { name: 'Seeker Stats', exact: true })).toBeVisible();

    const drawer = await openFilterDrawer(page);
    await chooseSelect(drawer, 'Instance', LONG_INSTANCE_NAME);
    await toggleStatus(drawer, 'Completed');
    await chooseSelect(drawer, 'Search type', 'Proactive');
    await chooseSelect(drawer, 'Search reason', 'Missing');
    await applyFilters(drawer);

    const chips = page.getByRole('list', { name: 'Active filters' }).locator('.filter-chip');
    await expect(chips).toHaveCount(4);
    const problems = await chips.evaluateAll((elements) => elements.flatMap((element) => {
      const button = element.querySelector('.filter-chip__remove');
      const value = element.querySelector('.filter-chip__value');
      if (!button || !value) {
        throw new Error('missing chip parts');
      }
      const box = button.getBoundingClientRect();
      const x = box.left + box.width / 2;
      const y = box.top + box.height / 2;
      const hit = (left: number, top: number): Element | null => document.elementFromPoint(left, top);
      const missed = [[-21, 0], [21, 0], [0, -21], [0, 21]]
        .filter(([dx, dy]) => hit(x + dx, y + dy) !== button)
        .map(([dx, dy]) => `${value.textContent}: ${dx},${dy}`);
      if (hit(value.getBoundingClientRect().right - 1, y) !== value) {
        missed.push(`${value.textContent}: value covered`);
      }
      return missed;
    }));
    expect(problems).toEqual([]);
  });
});
