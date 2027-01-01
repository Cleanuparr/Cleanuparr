import type { Locator, Page, Route } from '@playwright/test';
import { test, expect } from '../fixtures/base';
import { ensureAccordionExpanded } from '../helpers/ui';

const LONG_TITLE =
  'Some.Really.Long.Release.Title.2026.2160p.UHD.BluRay.REMUX.DV.HDR10.TrueHD.Atmos.7.1-GROUP';

const EMPTY_PAGE = { items: [], page: 1, pageSize: 50, totalCount: 0, totalPages: 1 };

const STALL_RULE = {
  id: 'stall-1',
  name: 'Half covered',
  enabled: true,
  maxStrikes: 3,
  privacyType: 'Both',
  contentType: 'All',
  minCompletionPercentage: 0,
  maxCompletionPercentage: 50,
  resetStrikesOnProgress: false,
  deletePrivateTorrentsFromClient: false,
  changeCategory: false,
};

interface Box {
  x: number;
  y: number;
  width: number;
  height: number;
  right: number;
  bottom: number;
}

async function boxOf(locator: Locator): Promise<Box> {
  const box = await locator.boundingBox();
  expect(box).not.toBeNull();
  const rect = box!;
  return {
    x: rect.x,
    y: rect.y,
    width: rect.width,
    height: rect.height,
    right: rect.x + rect.width,
    bottom: rect.y + rect.height,
  };
}

function centerY(rect: Box): number {
  return rect.y + rect.height / 2;
}

async function expectStableLayout(page: Page, check: () => Promise<void>): Promise<void> {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await expect(check).toPass({ timeout: 5_000 });
}

function inlineJson(route: Route, data: unknown, status = 200): Promise<void> {
  return route.fulfill({
    status,
    contentType: 'application/json',
    body: JSON.stringify(data),
  });
}

async function mockStrikes(page: Page): Promise<void> {
  await page.route(/\/api\/strikes/, (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/strikes/types') {
      return inlineJson(route, ['FailedImport', 'SlowSpeed', 'Stalled']);
    }
    if (path === '/api/strikes') {
      return inlineJson(route, {
        items: [
          {
            downloadItemId: 'item-1',
            downloadId: '0123456789abcdef0123456789abcdef01234567',
            title: LONG_TITLE,
            isMarkedForRemoval: true,
            isRemoved: false,
            isReturning: false,
            hasDryRunStrikes: false,
            totalStrikes: 3,
            strikesByType: { FailedImport: 1, SlowSpeed: 1, Stalled: 1 },
            latestStrikeAt: '2026-12-30T10:00:00Z',
            firstStrikeAt: '2026-12-30T09:00:00Z',
            strikes: [],
          },
        ],
        page: 1,
        pageSize: 50,
        totalCount: 1,
        totalPages: 1,
      });
    }
    return route.continue();
  });
}

function signalRPayload(payload: unknown): string {
  return `${JSON.stringify(payload)}\u001e`;
}

async function mockDashboardHub(
  page: Page,
  logs: unknown[],
  events: unknown[],
): Promise<void> {
  await page.route(/\/api\/hubs\/app\/negotiate/, (route) =>
    inlineJson(route, {
      negotiateVersion: 1,
      connectionId: 'layout-e2e',
      connectionToken: 'layout-e2e',
      availableTransports: [{ transport: 'WebSockets', transferFormats: ['Text', 'Binary'] }],
    }),
  );

  await page.routeWebSocket(/\/api\/hubs\/app/, (ws) => {
    ws.onMessage((message) => {
      const text = typeof message === 'string' ? message : message.toString('utf8');
      for (const frame of text.split('\u001e').filter(Boolean)) {
        let parsed: Record<string, unknown>;
        try {
          parsed = JSON.parse(frame) as Record<string, unknown>;
        } catch {
          continue;
        }
        if ('protocol' in parsed) {
          ws.send(signalRPayload({}));
          continue;
        }
        if (parsed.type !== 1 || typeof parsed.target !== 'string') {
          continue;
        }
        if (typeof parsed.invocationId === 'string') {
          ws.send(signalRPayload({ type: 3, invocationId: parsed.invocationId, result: null }));
        }
        switch (parsed.target) {
          case 'GetRecentLogs':
            ws.send(signalRPayload({ type: 1, target: 'LogsReceived', arguments: [logs] }));
            break;
          case 'GetRecentEvents':
            ws.send(signalRPayload({ type: 1, target: 'EventsReceived', arguments: [events] }));
            break;
          case 'GetRecentStrikes':
            ws.send(signalRPayload({ type: 1, target: 'StrikesReceived', arguments: [[]] }));
            break;
          case 'GetJobStatus':
            ws.send(signalRPayload({ type: 1, target: 'JobsStatusUpdate', arguments: [[]] }));
            break;
        }
      }
    });
  });

  await page.route(/\/api\/manualevents/, (route) => inlineJson(route, EMPTY_PAGE));
  await page.route(/\/api\/configuration\/general$/, (route) =>
    inlineJson(route, { displaySupportBanner: false, dryRun: false }),
  );
  await page.route(/\/api\/v2\/stats/, (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path.endsWith('/timeline')) {
      return inlineJson(route, []);
    }
    return inlineJson(route, {
      events: { total: 0, byType: {}, bySeverity: {} },
      strikes: { total: 0, byType: {}, recovered: 0 },
      removals: { total: 0, byReason: {} },
      cleaned: { total: 0, byReason: {} },
      searches: { total: 0, completed: 0, failed: 0, grabbed: 0, byReason: {} },
      jobs: { total: 0, completed: 0, failed: 0, byType: {} },
      timeframeHours: 24,
      generatedAt: '2026-12-30T10:00:00Z',
    });
  });
}

const SEEKER_SUMMARY = {
  totalSearchesAllTime: 120,
  searchesLast7Days: 12,
  searchesLast30Days: 40,
  uniqueItemsSearched: 77,
  pendingReplacementSearches: 2,
  enabledInstances: 2,
  perInstanceStats: [
    {
      instanceId: 'sonarr-1',
      instanceName: 'Sonarr Main',
      instanceType: 'Sonarr',
      instanceVersion: 4,
      itemsTracked: 10,
      totalSearchCount: 5,
      lastSearchedAt: '2026-12-30T10:00:00Z',
      lastProcessedAt: '2026-12-30T10:00:00Z',
      currentCycleId: 'cycle-0001',
      cycleItemsSearched: 3,
      cycleItemsTotal: 8,
      cycleStartedAt: '2026-12-29T09:00:00Z',
      cycleItemsRemaining: 5,
      cycleCompletedAt: null,
      lastCycleStartedAt: '2026-12-27T09:00:00Z',
      lastCycleCompletedAt: '2026-12-28T13:00:00Z',
      funnel: null,
    },
    {
      instanceId: 'radarr-1',
      instanceName: 'Radarr Main',
      instanceType: 'Radarr',
      instanceVersion: 5,
      itemsTracked: 8,
      totalSearchCount: 2,
      lastSearchedAt: '2026-12-30T09:00:00Z',
      lastProcessedAt: '2026-12-30T09:00:00Z',
      currentCycleId: 'cycle-0002',
      cycleItemsSearched: 1,
      cycleItemsTotal: 4,
      cycleStartedAt: '2026-12-29T08:00:00Z',
      cycleItemsRemaining: 3,
      cycleCompletedAt: null,
      lastCycleStartedAt: null,
      lastCycleCompletedAt: null,
      funnel: null,
    },
  ],
};

const CF_STATS = {
  totalTracked: 100,
  belowCutoff: 30,
  atOrAboveCutoff: 70,
  monitored: 90,
  unmonitored: 10,
  recentUpgrades: 4,
  perInstanceStats: [],
};

const CF_INSTANCES = {
  instances: [{ id: 'sonarr-1', name: 'Sonarr Main', itemType: 'Sonarr' }],
};

async function mockSeekerStats(page: Page): Promise<void> {
  await page.route(/\/api\/seeker\/search-stats\/summary/, (route) =>
    inlineJson(route, SEEKER_SUMMARY),
  );
  await page.route(/\/api\/seeker\/search-stats\/events/, (route) =>
    inlineJson(route, EMPTY_PAGE),
  );
  await page.route(/\/api\/seeker\/cf-scores(\/|\?|$)/, (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path.endsWith('/stats')) {
      return inlineJson(route, CF_STATS);
    }
    if (path.endsWith('/instances')) {
      return inlineJson(route, CF_INSTANCES);
    }
    return inlineJson(route, EMPTY_PAGE);
  });
}

async function mockSeekerConfig(page: Page): Promise<void> {
  await page.route(/\/api\/configuration\/seeker$/, (route) =>
    inlineJson(route, {
      searchEnabled: true,
      searchInterval: 5,
      proactiveSearchEnabled: true,
      selectionStrategy: 'BalancedWeighted',
      useRoundRobin: true,
      postReleaseGraceHours: 6,
      quietHoursEnabled: false,
      quietHoursStart: '23:00:00',
      quietHoursEnd: '07:00:00',
      instances: [
        {
          arrInstanceId: '11111111-1111-1111-1111-111111111111',
          instanceName: 'Sonarr',
          instanceType: 'Sonarr',
          instanceVersion: 4,
          enabled: true,
          skipTags: [],
          includeTags: [],
          arrInstanceEnabled: true,
          activeDownloadLimit: 3,
          ignoreStruckDownloads: false,
          recentGrabWindowHours: 24,
          restUnitsEnabled: false,
          restMaxDays: 30,
          minCycleTimeDays: 7,
          monitoredOnly: true,
          useCutoff: false,
          useCustomFormatScore: false,
          readsCustomFormatScores: true,
          choosesMonitoredOnly: true,
          sonarrSearchMode: 'Auto',
          radarrReleaseGate: 'ReleaseDate',
        },
      ],
    }),
  );
}

async function mockDownloadCleaner(page: Page): Promise<void> {
  await page.route(/\/api\/configuration\/download_client\/types$/, (route) =>
    inlineJson(route, {
      types: [
        {
          typeName: 'qBittorrent',
          supportsHttpAuth: true,
          authFields: ['Username', 'Password'],
          capabilities: [
            'QueueCheck',
            'FileBlocking',
            'OrphanClaims',
            'SeedingCleanup',
            'Unlinked',
            'TagFiltering',
            'SeedersFiltering',
            'DeadTorrent',
            'IgnoreSeeders',
            'Tagging',
          ],
        },
      ],
    }),
  );
  await page.route(/\/api\/configuration\/download_cleaner$/, (route) =>
    inlineJson(route, {
      enabled: true,
      cronExpression: '0 0/15 * ? * * *',
      useAdvancedScheduling: false,
      ignoredDownloads: [],
      clients: [
        {
          downloadClientId: 'client-qb',
          downloadClientName: 'qBit box',
          downloadClientEnabled: true,
          downloadClientTypeName: 'qBittorrent',
          seedingRules: [],
          unlinkedConfig: {
            enabled: true,
            targetCategory: 'unlinked',
            useTag: false,
            recheckHardLinksBeforeCleanup: false,
            ignoredRootDirs: [],
            categories: ['tv'],
          },
          deadTorrentConfig: {
            enabled: true,
            targetCategory: 'dead',
            useTag: false,
            ignoreSeeders: false,
            maxStrikes: 3,
            categories: ['movies'],
          },
          orphanedFilesConfig: {
            enabled: true,
            scanDirectories: ['/data/torrents'],
            orphanedDirectory: '/data/orphaned',
            excludePatterns: [],
            minFileAgeHours: 12,
            purgeAfterHours: 48,
          },
        },
      ],
    }),
  );
}

async function mockQueueCleaner(page: Page): Promise<void> {
  await page.route(/\/api\/configuration\/queue_cleaner$/, (route) =>
    inlineJson(route, {
      enabled: true,
      cronExpression: '0 0/10 * ? * * *',
      useAdvancedScheduling: false,
      ignoredDownloads: [],
      processNoContentId: false,
      failedImport: {
        maxStrikes: 3,
        ignorePrivate: false,
        deletePrivate: false,
        skipIfNotFoundInClient: false,
        patterns: [],
        changeCategory: false,
        forceImport: false,
        forceImportMaxTries: 3,
      },
      downloadingMetadataMaxStrikes: 3,
      errored: { maxStrikes: 0, ignorePrivate: false, deletePrivate: false, changeCategory: false },
    }),
  );
  await page.route(/\/api\/queue-rules\/stall$/, (route) => inlineJson(route, []));
  await page.route(/\/api\/queue-rules\/slow$/, (route) => inlineJson(route, []));
}

function channelLuminance(channel: number): number {
  const value = channel / 255;
  return value <= 0.03928 ? value / 12.92 : Math.pow((value + 0.055) / 1.055, 2.4);
}

function relativeLuminance(rgb: number[]): number {
  return (
    0.2126 * channelLuminance(rgb[0]) +
    0.7152 * channelLuminance(rgb[1]) +
    0.0722 * channelLuminance(rgb[2])
  );
}

function contrastRatio(first: number[], second: number[]): number {
  const light = Math.max(relativeLuminance(first), relativeLuminance(second));
  const dark = Math.min(relativeLuminance(first), relativeLuminance(second));
  return (light + 0.05) / (dark + 0.05);
}

async function drawerLabelStyles(
  page: Page,
): Promise<{ text: string; transform: string; fontSize: string }[]> {
  return page.locator('.drawer').evaluate((drawer) =>
    Array.from(drawer.querySelectorAll('.select-label, .filter-group__label')).map((element) => {
      const style = getComputedStyle(element);
      return {
        text: (element.textContent ?? '').trim(),
        transform: style.textTransform,
        fontSize: style.fontSize,
      };
    }),
  );
}

test.describe('Strikes row layout', () => {
  for (const width of [390, 900, 1200]) {
    test(`wraps the row so the title keeps the first line at ${width}px`, async ({
      authenticatedPage: page,
    }) => {
      await page.setViewportSize({ width, height: 900 });
      await mockStrikes(page);
      await page.goto('/strikes');

      const row = page.locator('.strike-row').first();
      await expect(row).toBeVisible();
      const title = row.locator('.strike-row__title');
      await expect(title).toHaveText(LONG_TITLE);

      await expectStableLayout(page, async () => {
        const rowBox = await boxOf(row);
        const titleBox = await boxOf(title);
        expect(titleBox.width).toBeGreaterThan(rowBox.width / 2);

        const deleteBox = await boxOf(row.locator('.strike-row__delete'));
        const chevronBox = await boxOf(row.locator('.strike-row__chevron'));
        expect(Math.abs(centerY(deleteBox) - centerY(titleBox))).toBeLessThan(2);
        expect(Math.abs(centerY(chevronBox) - centerY(titleBox))).toBeLessThan(2);
      });
    });
  }

  test('keeps the row on one line above 1280px', async ({ authenticatedPage: page }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await mockStrikes(page);
    await page.goto('/strikes');

    const row = page.locator('.strike-row').first();
    await expect(row).toBeVisible();
    await expectStableLayout(page, async () => {
      const titleBox = await boxOf(row.locator('.strike-row__title'));
      const titleCenter = centerY(titleBox);
      const targets = [
        row.locator('.strike-row__hash'),
        row.locator('.strike-row__total'),
        row.locator('.strike-row__time'),
        row.locator('.strike-row__delete'),
        row.locator('.strike-row__chevron'),
        row.locator('.strike-row__type-badges'),
      ];
      for (const target of targets) {
        const box = await boxOf(target);
        expect(Math.abs(centerY(box) - titleCenter)).toBeLessThan(2);
      }
    });
  });
});

test.describe('Seeker settings instance fields', () => {
  test('spaces consecutive fields and keeps them full width', async ({ authenticatedPage: page }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await mockSeekerConfig(page);
    await page.goto('/settings/seeker');

    const details = page.locator('.instance-row__details').first();
    await expect(details).toBeVisible();

    await expectStableLayout(page, async () => {
      const metrics = await details.evaluate((element) => {
        const detailsRect = element.getBoundingClientRect();
        const children = Array.from(element.children)
          .map((child) => {
            const rect = child.getBoundingClientRect();
            return {
              tag: child.tagName,
              top: rect.top,
              bottom: rect.bottom,
              width: rect.width,
              height: rect.height,
            };
          })
          .filter((child) => child.height > 0 && child.width > 0)
          .sort((first, second) => first.top - second.top);
        const select = children.find((child) => child.tag === 'APP-SELECT');
        return { detailsWidth: detailsRect.width, children, selectWidth: select?.width ?? 0 };
      });

      expect(metrics.children.length).toBeGreaterThan(2);
      for (let index = 1; index < metrics.children.length; index += 1) {
        const gap = metrics.children[index].top - metrics.children[index - 1].bottom;
        expect(gap).toBeGreaterThanOrEqual(16);
      }
      expect(metrics.selectWidth).toBeGreaterThan(400);
      expect(Math.abs(metrics.selectWidth - metrics.detailsWidth)).toBeLessThan(2);
    });
  });
});

test.describe('Dashboard layout', () => {
  test('keeps both dashboard cards within the viewport with a long log line', async ({
    authenticatedPage: page,
  }) => {
    await page.setViewportSize({ width: 390, height: 900 });
    const longLog = `LONGLOG-${'x'.repeat(400)}`;
    const longEvent = `LONGEVENT-${'y'.repeat(400)}`;
    await mockDashboardHub(
      page,
      [
        {
          timestamp: '2026-12-30T10:00:00Z',
          level: 'Information',
          message: longLog,
          category: 'SYSTEM',
        },
      ],
      [
        {
          id: 'event-1',
          timestamp: '2026-12-30T10:00:00Z',
          eventType: 'DownloadCleaned',
          message: longEvent,
          severity: 'Warning',
          isDryRun: false,
        },
      ],
    );
    await page.goto('/dashboard');

    await expect(page.locator('.timeline__message').filter({ hasText: 'LONGLOG-' })).toBeVisible();
    await expect(page.locator('.timeline__message').filter({ hasText: 'LONGEVENT-' })).toBeVisible();

    const viewportWidth = page.viewportSize()!.width;
    const cards = page.locator('.logs-events-row > app-card');
    await expect(cards).toHaveCount(2);

    await expectStableLayout(page, async () => {
      const measurements = await cards.evaluateAll((elements) =>
        elements.map((element) => {
          const card = element.querySelector('.card') as HTMLElement;
          const link = element.querySelector('.card-header__link') as HTMLElement;
          const cardRect = card.getBoundingClientRect();
          const linkRect = link.getBoundingClientRect();
          return {
            cardLeft: cardRect.left,
            cardRight: cardRect.right,
            linkLeft: linkRect.left,
            linkRight: linkRect.right,
          };
        }),
      );

      for (const measurement of measurements) {
        expect(measurement.cardRight).toBeLessThanOrEqual(viewportWidth + 0.5);
        expect(measurement.linkLeft).toBeGreaterThanOrEqual(measurement.cardLeft - 0.5);
        expect(measurement.linkRight).toBeLessThanOrEqual(measurement.cardRight + 0.5);
      }
    });
    for (const card of await cards.all()) {
      await expect(card.getByRole('link', { name: 'View All' })).toBeVisible();
    }
  });

  test('keeps a long manual event link inside its card', async ({ authenticatedPage: page }) => {
    await page.setViewportSize({ width: 390, height: 900 });
    const longUrl = `https://example.com/${'a'.repeat(160)}`;
    await page.route(/\/api\/manualevents/, (route) =>
      inlineJson(route, {
        items: [
          {
            id: 'manual-1',
            timestamp: '2026-12-30T10:00:00Z',
            message: `Open ${longUrl}`,
            severity: 'Warning',
            isResolved: false,
            isDryRun: false,
          },
        ],
        page: 1,
        pageSize: 20,
        totalCount: 1,
        totalPages: 1,
      }),
    );
    await page.route(/\/api\/configuration\/general$/, (route) =>
      inlineJson(route, { displaySupportBanner: false, dryRun: false }),
    );
    await page.route(/\/api\/v2\/stats/, (route) => {
      const path = new URL(route.request().url()).pathname;
      if (path.endsWith('/timeline')) {
        return inlineJson(route, []);
      }
      return inlineJson(route, {
        events: { total: 0, byType: {}, bySeverity: {} },
        strikes: { total: 0, byType: {}, recovered: 0 },
        removals: { total: 0, byReason: {} },
        cleaned: { total: 0, byReason: {} },
        searches: { total: 0, completed: 0, failed: 0, grabbed: 0, byReason: {} },
        jobs: { total: 0, completed: 0, failed: 0, byType: {} },
        timeframeHours: 24,
        generatedAt: '2026-12-30T10:00:00Z',
      });
    });
    await page.route(/\/api\/hubs\/app\/negotiate/, (route) =>
      inlineJson(route, {
        negotiateVersion: 1,
        connectionId: 'layout-e2e',
        connectionToken: 'layout-e2e',
        availableTransports: [{ transport: 'WebSockets', transferFormats: ['Text', 'Binary'] }],
      }),
    );
    await page.routeWebSocket(/\/api\/hubs\/app/, (ws) => {
      ws.onMessage((message) => {
        const text = typeof message === 'string' ? message : message.toString('utf8');
        for (const frame of text.split('\u001e').filter(Boolean)) {
          let parsed: Record<string, unknown>;
          try {
            parsed = JSON.parse(frame) as Record<string, unknown>;
          } catch {
            continue;
          }
          if ('protocol' in parsed) {
            ws.send(signalRPayload({}));
            continue;
          }
          if (parsed.type === 1 && typeof parsed.invocationId === 'string') {
            ws.send(signalRPayload({ type: 3, invocationId: parsed.invocationId, result: null }));
          }
        }
      });
    });
    await page.goto('/dashboard');

    const banner = page.locator('.manual-event');
    await expect(banner).toBeVisible();
    const link = banner.locator('.manual-event__message a');
    await expect(link).toBeVisible();

    await expectStableLayout(page, async () => {
      const bannerBox = await boxOf(banner);
      const linkBox = await boxOf(link);
      expect(linkBox.x).toBeGreaterThanOrEqual(bannerBox.x - 0.5);
      expect(linkBox.right).toBeLessThanOrEqual(bannerBox.right + 0.5);
    });
  });
});

test.describe('Seeker stats layout and labels', () => {
  test('leaves 24px between the numbers, the cards and the list toolbar', async ({
    authenticatedPage: page,
  }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await mockSeekerStats(page);
    await page.goto('/seeker-stats');

    const statsBar = page.locator('.stats-bar');
    const cards = page.locator('.instance-cards');
    await expect(statsBar).toBeVisible();
    await expect(cards).toBeVisible();

    await expectStableLayout(page, async () => {
      const statsBox = await boxOf(statsBar);
      const cardsBox = await boxOf(cards);
      expect(cardsBox.y - statsBox.bottom).toBeGreaterThanOrEqual(23.5);
      expect(cardsBox.y - statsBox.bottom).toBeLessThanOrEqual(24.5);

      const cardGap = await cards.evaluate((element) => {
        const items = Array.from(element.children) as HTMLElement[];
        const first = items[0].getBoundingClientRect();
        const second = items[1].getBoundingClientRect();
        return second.left - first.right;
      });
      expect(cardGap).toBeGreaterThanOrEqual(11.5);
      expect(cardGap).toBeLessThanOrEqual(12.5);

      const toolbarBox = await boxOf(page.locator('.toolbar__filters'));
      expect(toolbarBox.y - cardsBox.bottom).toBeGreaterThanOrEqual(23.5);
      expect(toolbarBox.y - cardsBox.bottom).toBeLessThanOrEqual(24.5);
    });
  });

  test('leaves 24px below the stats bar on Quality Scores and Upgrades', async ({
    authenticatedPage: page,
  }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await mockSeekerStats(page);
    await page.goto('/seeker-stats?tab=quality');

    const qualityStats = page.locator('.stats-bar');
    await expect(qualityStats.getByText('Tracked', { exact: true })).toBeVisible();
    const qualityCard = page.locator('.tab-content app-card').first();
    await expectStableLayout(page, async () => {
      const qualityStatsBox = await boxOf(qualityStats);
      const qualityCardBox = await boxOf(qualityCard);
      expect(qualityCardBox.y - qualityStatsBox.bottom).toBeGreaterThanOrEqual(23.5);
      expect(qualityCardBox.y - qualityStatsBox.bottom).toBeLessThanOrEqual(24.5);
    });

    await page.getByRole('tab', { name: 'Upgrades' }).click();
    await expect(page.getByRole('tab', { name: 'Upgrades' })).toHaveAttribute('aria-selected', 'true');
    const upgradeStats = page.locator('.stats-bar');
    await expect(upgradeStats.getByText('Total Upgrades', { exact: true })).toBeVisible();
    const upgradeCard = page.locator('.tab-content app-card').first();
    await expectStableLayout(page, async () => {
      const upgradeStatsBox = await boxOf(upgradeStats);
      const upgradeCardBox = await boxOf(upgradeCard);
      expect(upgradeCardBox.y - upgradeStatsBox.bottom).toBeGreaterThanOrEqual(23.5);
      expect(upgradeCardBox.y - upgradeStatsBox.bottom).toBeLessThanOrEqual(24.5);
    });
  });

  test('keeps drawer labels at the Quality Scores label size and without capitals', async ({
    authenticatedPage: page,
  }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await mockSeekerStats(page);
    await page.goto('/seeker-stats?tab=quality');

    const filtersButton = page.getByRole('button', { name: 'Filters', exact: true });
    await expect(filtersButton).toBeVisible();
    await filtersButton.click();
    await expect(page.locator('.drawer')).toBeVisible();
    let expectedSize = '';
    await expectStableLayout(page, async () => {
      const qualityLabels = await drawerLabelStyles(page);
      expect(qualityLabels.length).toBeGreaterThan(0);
      expectedSize = qualityLabels[0].fontSize;
      for (const label of qualityLabels) {
        expect(label.transform).toBe('none');
        expect(label.fontSize).toBe(expectedSize);
      }
    });
    await page.locator('.drawer').getByRole('button', { name: 'Close' }).click();
    await expect(page.locator('.drawer')).toHaveCount(0);

    await page.getByRole('tab', { name: 'Searches' }).click();
    await expect(page.getByRole('tab', { name: 'Searches' })).toHaveAttribute('aria-selected', 'true');
    await page.getByRole('button', { name: 'Filters', exact: true }).click();
    await expect(page.locator('.drawer')).toBeVisible();
    await expectStableLayout(page, async () => {
      const searchesLabels = await drawerLabelStyles(page);
      expect(searchesLabels.length).toBeGreaterThanOrEqual(7);
      expect(searchesLabels.some((label) => label.text === 'Status')).toBe(true);
      for (const label of searchesLabels) {
        expect(label.transform).toBe('none');
        expect(label.fontSize).toBe(expectedSize);
      }
    });
    await page.locator('.drawer').getByRole('button', { name: 'Close' }).click();
    await expect(page.locator('.drawer')).toHaveCount(0);

    await page.getByRole('tab', { name: 'Upgrades' }).click();
    await expect(page.getByRole('tab', { name: 'Upgrades' })).toHaveAttribute('aria-selected', 'true');
    await page.getByRole('button', { name: 'Filters', exact: true }).click();
    await expect(page.locator('.drawer')).toBeVisible();
    await expectStableLayout(page, async () => {
      const upgradeLabels = await drawerLabelStyles(page);
      expect(upgradeLabels.length).toBeGreaterThanOrEqual(2);
      for (const label of upgradeLabels) {
        expect(label.transform).toBe('none');
        expect(label.fontSize).toBe(expectedSize);
      }
    });
  });

  test('shortens a long instance name instead of widening its card on phones', async ({
    authenticatedPage: page,
  }) => {
    await page.setViewportSize({ width: 390, height: 900 });
    await mockSeekerStats(page);
    await page.route(/\/api\/seeker\/search-stats\/summary/, (route) =>
      inlineJson(route, {
        ...SEEKER_SUMMARY,
        perInstanceStats: [
          {
            ...SEEKER_SUMMARY.perInstanceStats[0],
            instanceName: 'Sonarr for documentaries and foreign language shows',
          },
        ],
      }),
    );
    await page.goto('/seeker-stats');

    const card = page.locator('.instance-card');
    await expect(card).toBeVisible();
    await expectStableLayout(page, async () => {
      const cardBox = await boxOf(card);
      const listBox = await boxOf(page.locator('.instance-cards'));
      expect(cardBox.right).toBeLessThanOrEqual(listBox.right + 1);
      const clipped = await card
        .locator('.instance-card__name')
        .evaluate((element) => element.scrollWidth > element.clientWidth);
      expect(clipped).toBe(true);
    });
  });

  test('sizes the search input to the full toolbar width on phones', async ({
    authenticatedPage: page,
  }) => {
    await page.setViewportSize({ width: 390, height: 900 });
    await mockSeekerStats(page);
    await page.goto('/seeker-stats');

    await expect(page.locator('.toolbar__filters app-input')).toBeVisible();
    await expectStableLayout(page, async () => {
      const widths = await page.locator('.toolbar__filters').evaluate((element) => {
        const input = element.querySelector('app-input') as HTMLElement;
        const select = element.querySelector('app-select') as HTMLElement;
        return {
          filters: element.getBoundingClientRect().width,
          input: input.getBoundingClientRect().width,
          select: select.getBoundingClientRect().width,
        };
      });
      expect(Math.abs(widths.select - widths.filters)).toBeLessThan(1);
      expect(Math.abs(widths.input - widths.filters)).toBeLessThan(1);
    });
  });

  test('keeps the narrow tablet select at 150px and the search input capped at 400px', async ({
    authenticatedPage: page,
  }) => {
    await page.setViewportSize({ width: 900, height: 900 });
    await mockStrikes(page);
    await page.goto('/strikes');

    await expect(page.locator('.toolbar__filters app-input')).toBeVisible();
    await expectStableLayout(page, async () => {
      const widths = await page.locator('.toolbar__filters').evaluate((element) => {
        const input = element.querySelector('app-input') as HTMLElement;
        const select = element.querySelector('app-select') as HTMLElement;
        const style = getComputedStyle(element);
        return {
          filters: element.getBoundingClientRect().width,
          gap: parseFloat(style.columnGap || style.gap),
          input: input.getBoundingClientRect().width,
          select: select.getBoundingClientRect().width,
        };
      });
      expect(Math.abs(widths.select - 150)).toBeLessThan(1);
      const available = widths.filters - widths.select - widths.gap;
      expect(Math.abs(widths.input - Math.min(400, available))).toBeLessThan(1);
    });
  });
});

test.describe('Card actions inside settings', () => {
  test('aligns the Save button with the fields in an open Download Cleaner section', async ({
    authenticatedPage: page,
  }) => {
    await page.setViewportSize({ width: 1000, height: 900 });
    await mockDownloadCleaner(page);
    await page.goto('/settings/download-cleaner');

    const accordion = page.locator('app-accordion').filter({ hasText: 'Orphaned Files' });
    await expect(accordion).toBeVisible();
    const saveButton = accordion.getByRole('button', { name: 'Save', exact: true });
    await ensureAccordionExpanded(page, 'Orphaned Files', saveButton);
    await expect(saveButton).toBeVisible();

    const field = accordion.locator('app-chip-input').filter({ hasText: 'Scan Directories' });
    await expect(field).toBeVisible();

    await expectStableLayout(page, async () => {
      const fieldBox = await boxOf(field);
      const buttonBox = await boxOf(saveButton);
      expect(Math.abs(buttonBox.right - fieldBox.right)).toBeLessThan(1);
    });
  });

  test('spaces the strikes panel Save button from the last field by the stack gap', async ({
    authenticatedPage: page,
  }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.route(
      /\/api\/configuration\/(chaptarr|lazylibrarian|lidarr|radarr|readarr|sonarr|sportarr|whisparr)$/,
      (route) => {
        const type = new URL(route.request().url()).pathname.split('/').pop();
        return inlineJson(
          route,
          type === 'sonarr'
            ? {
                failedImportMaxStrikes: -1,
                instances: [
                  {
                    id: 'sonarr-1',
                    enabled: true,
                    name: 'Sonarr Main',
                    url: 'http://sonarr:8989',
                    apiKey: 'key',
                    version: 4,
                  },
                ],
              }
            : { failedImportMaxStrikes: -1, instances: [] },
        );
      },
    );
    await page.goto('/settings/arr');

    const section = page.locator('app-arr-section#sonarr');
    await expect(section).toBeVisible();
    await section.getByRole('button', { name: 'Strikes', exact: true }).click();
    const panel = section.locator('.strikes-panel');
    await expect(panel).toBeVisible();
    const field = panel.locator('.form-stack > app-toggle');
    const saveButton = panel.getByRole('button', { name: 'Save Settings', exact: true });
    const actions = panel.locator('.card-actions app-button');
    await expect(field).toBeVisible();
    await expect(saveButton).toBeVisible();

    await expectStableLayout(page, async () => {
      const stackGap = await panel
        .locator('.form-stack')
        .evaluate((element) => parseFloat(getComputedStyle(element).rowGap));
      const fieldBox = await boxOf(field);
      const actionsBox = await boxOf(actions);
      const gap = actionsBox.y - fieldBox.bottom;
      expect(stackGap).toBeGreaterThanOrEqual(16);
      expect(Math.abs(gap - stackGap)).toBeLessThan(1);
    });
  });

  test('keeps the disabled bar Save button opaque, readable and visible in both themes', async ({
    authenticatedPage: page,
  }) => {
    await page.route(/\/api\/configuration\/general$/, (route) =>
      inlineJson(route, {
        displaySupportBanner: false,
        dryRun: true,
        httpMaxRetries: 3,
        httpTimeout: 30,
        httpCertificateValidation: 'Enabled',
        httpSendUserAgent: false,
        statusCheckEnabled: true,
        strikeInactivityWindowHours: 24,
        historyRetentionDays: 365,
        ignoredDownloads: [],
        connectivityCheckEnabled: false,
        connectivityCheckUrls: [],
        auth: {
          disableAuthForLocalAddresses: false,
          trustForwardedHeaders: false,
          trustedNetworks: [],
        },
        log: {
          level: 'Information',
          rollingSizeMB: 10,
          retainedFileCount: 5,
          timeLimitHours: 168,
          archiveEnabled: false,
          archiveRetainedCount: 3,
          archiveTimeLimitHours: 720,
        },
      }),
    );

    for (const theme of ['dark', 'light']) {
      await page.evaluate((value) => localStorage.setItem('cleanuparr-theme', value), theme);
      await page.goto('/settings/general');
      const saveButton = page.locator('.form-actions button');
      await expect(saveButton).toBeDisabled();
      await expect(page.locator('html')).toHaveAttribute('data-theme', theme);

      await expectStableLayout(page, async () => {
        const pixels = await saveButton.evaluate((element) => {
          const style = getComputedStyle(element);
          const canvas = document.createElement('canvas');
          canvas.width = 1;
          canvas.height = 1;
          const context = canvas.getContext('2d')!;
          const sample = (color: string) => {
            context.clearRect(0, 0, 1, 1);
            context.fillStyle = color;
            context.fillRect(0, 0, 1, 1);
            return Array.from(context.getImageData(0, 0, 1, 1).data);
          };
          const background = sample(style.backgroundColor);
          context.clearRect(0, 0, 1, 1);
          context.fillStyle = style.backgroundColor;
          context.fillRect(0, 0, 1, 1);
          context.fillStyle = style.color;
          context.fillRect(0, 0, 1, 1);
          const text = Array.from(context.getImageData(0, 0, 1, 1).data);
          const page = sample(getComputedStyle(document.body).backgroundColor);
          return { opacity: style.opacity, background, text, page };
        });
        expect(pixels.opacity).toBe('1');
        expect(pixels.background[3]).toBe(255);
        expect(contrastRatio(pixels.background, pixels.text)).toBeGreaterThanOrEqual(3);
        expect(contrastRatio(pixels.background, pixels.page)).toBeGreaterThanOrEqual(1.4);
      });
    }
  });
});

test.describe('General settings safety notice', () => {
  test('keeps both dry run sentences in one text element at 390px', async ({
    authenticatedPage: page,
  }) => {
    await page.setViewportSize({ width: 390, height: 900 });
    await page.route(/\/api\/configuration\/general$/, (route) =>
      inlineJson(route, {
        displaySupportBanner: false,
        dryRun: true,
        httpMaxRetries: 3,
        httpTimeout: 30,
        httpCertificateValidation: 'Enabled',
        httpSendUserAgent: false,
        statusCheckEnabled: true,
        strikeInactivityWindowHours: 24,
        historyRetentionDays: 365,
        ignoredDownloads: [],
        connectivityCheckEnabled: false,
        connectivityCheckUrls: [],
        auth: {
          disableAuthForLocalAddresses: false,
          trustForwardedHeaders: false,
          trustedNetworks: [],
        },
        log: {
          level: 'Information',
          rollingSizeMB: 10,
          retainedFileCount: 5,
          timeLimitHours: 168,
          archiveEnabled: false,
          archiveRetainedCount: 3,
          archiveTimeLimitHours: 720,
        },
      }),
    );
    await page.goto('/settings/general');

    const dryRunSwitch = page.getByRole('switch', { name: 'Dry Run Mode', exact: true });
    await expect(dryRunSwitch).toBeVisible();
    await dryRunSwitch.click();

    const notice = page.locator('.safety-state');
    await expect(notice).toContainText('Takes effect when you save');
    await expectStableLayout(page, async () => {
      const metrics = await notice.evaluate((element) => {
        const noticeRect = element.getBoundingClientRect();
        const spans = Array.from(element.querySelectorAll(':scope > span')) as HTMLElement[];
        const text = spans[0];
        const textRect = text ? text.getBoundingClientRect() : { width: 0 };
        return {
          directSpanCount: spans.length,
          noticeWidth: noticeRect.width,
          textWidth: textRect.width,
          text: text?.textContent ?? '',
        };
      });
      expect(metrics.directSpanCount).toBe(1);
      expect(metrics.text).toContain('matches. Takes effect when you save.');
      expect(metrics.textWidth).toBeGreaterThan(metrics.noticeWidth * 0.6);
    });
  });
});

test.describe('Accordion alignment', () => {
  test('aligns the first accordion title with the card title above it', async ({
    authenticatedPage: page,
  }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await mockQueueCleaner(page);
    await page.goto('/settings/queue-cleaner');

    const cardTitle = page.locator('app-card .card__title').first();
    const accordionTitle = page.locator('app-accordion .accordion__title').first();
    await expect(cardTitle).toBeVisible();
    await expect(accordionTitle).toBeVisible();
    await expect(accordionTitle).toHaveText('Failed Import');

    await expectStableLayout(page, async () => {
      const cardBox = await boxOf(cardTitle);
      const accordionBox = await boxOf(accordionTitle);
      expect(Math.abs(cardBox.x - accordionBox.x)).toBeLessThan(1);
    });
  });
});

test.describe('Collapsed menu and narrow pages', () => {
  test('centers the logo and the icons in the collapsed menu', async ({
    authenticatedPage: page,
  }) => {
    await page.setViewportSize({ width: 800, height: 900 });
    await page.goto('/dashboard');
    const sidebar = page.locator('.sidebar--collapsed');
    await expect(sidebar).toBeVisible();

    await expectStableLayout(page, async () => {
      const offsets = await sidebar.evaluate((element) => {
        const rail = element.getBoundingClientRect();
        const middle = rail.x + element.clientWidth / 2;
        return Array.from(
          element.querySelectorAll('.sidebar__logo-img, .sidebar__nav ng-icon, .sidebar__footer ng-icon'),
        ).map((icon) => {
          const box = icon.getBoundingClientRect();
          return Math.abs(box.x + box.width / 2 - middle);
        });
      });
      expect(offsets.length).toBeGreaterThan(10);
      expect(Math.max(...offsets)).toBeLessThanOrEqual(1);
    });
  });

  for (const { route, name, placeholder, width } of [
    { route: '/events', name: 'Events', placeholder: 'Search events...', width: 800 },
    { route: '/events', name: 'Events', placeholder: 'Search events...', width: 1024 },
    { route: '/logs', name: 'Logs', placeholder: 'Search logs...', width: 900 },
    { route: '/logs', name: 'Logs', placeholder: 'Search logs...', width: 1024 },
  ]) {
    test(`keeps the ${name} search box wide and clear of Refresh at ${width}px`, async ({
      authenticatedPage: page,
    }) => {
      await page.setViewportSize({ width, height: 900 });
      await page.emulateMedia({ reducedMotion: 'reduce' });
      await page.goto(route);
      const search = page.locator('.toolbar__filters app-input').filter({
        has: page.getByPlaceholder(placeholder),
      });
      await expect(search).toBeVisible();

      await expectStableLayout(page, async () => {
        // The page is narrower until the menu has collapsed
        expect((await boxOf(page.locator('.sidebar--collapsed'))).width).toBe(64);
        const searchBox = await boxOf(search);
        const refreshBox = await boxOf(page.getByRole('button', { name: 'Refresh', exact: true }));
        expect(searchBox.width).toBeGreaterThanOrEqual(150);
        const apart = searchBox.right <= refreshBox.x
          || searchBox.bottom <= refreshBox.y
          || searchBox.y >= refreshBox.bottom;
        expect(apart).toBe(true);
      });
    });
  }

  for (const width of [360, 800, 1024, 1300]) {
    test(`keeps the log copy button on the first line at ${width}px`, async ({
      authenticatedPage: page,
    }) => {
      await page.setViewportSize({ width, height: 900 });
      const shared = { timestamp: '2026-07-30T12:00:00Z', level: 'Error' };
      const message = 'Error creating download service for Transmission';
      await mockDashboardHub(page, [
        { ...shared, message },
        { ...shared, message, jobName: 'QueueCleaner', exception: 'Boom' },
        { ...shared, message, jobName: 'QueueCleaner', category: 'Sonarr', exception: 'Boom' },
        {
          ...shared,
          message: `${message} ${LONG_TITLE}`,
          jobName: 'DownloadCleaner',
          category: 'Whisparr',
          downloadClientType: 'Transmission',
          exception: 'Boom',
        },
      ], []);
      await page.goto('/logs');
      const rows = page.locator('.log-entry__row');
      await expect(rows).toHaveCount(4);

      await expectStableLayout(page, async () => {
        for (let index = 0; index < 4; index++) {
          const row = rows.nth(index);
          const rowBox = await boxOf(row);
          const time = await boxOf(row.locator('.log-entry__time'));
          const copy = await boxOf(row.locator('.log-entry__copy ng-icon'));
          const text = await boxOf(row.locator('.log-entry__message'));
          expect(Math.abs(centerY(copy) - centerY(time)), `row ${index}`).toBeLessThanOrEqual(1);
          expect(rowBox.right - copy.right, `row ${index}`).toBeLessThanOrEqual(21);
          expect(text.right, `row ${index}`).toBeLessThanOrEqual(copy.x);
          expect(text.width, `row ${index}`).toBeGreaterThanOrEqual(200);
        }
      });
    });
  }

  test('keeps the coverage gap title readable in both themes', async ({
    authenticatedPage: page,
  }) => {
    await mockQueueCleaner(page);
    await page.route(/\/api\/queue-rules\/stall$/, (route) => inlineJson(route, [STALL_RULE]));

    for (const theme of ['dark', 'light']) {
      await page.evaluate((value) => localStorage.setItem('cleanuparr-theme', value), theme);
      await page.goto('/settings/queue-cleaner');
      await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
      const title = page.locator('.coverage-warning__title').first();
      await ensureAccordionExpanded(page, 'Stalled Download Rules', title);

      await expectStableLayout(page, async () => {
        const pixels = await title.evaluate((element) => {
          const canvas = document.createElement('canvas');
          canvas.width = 1;
          canvas.height = 1;
          const context = canvas.getContext('2d')!;
          const paint = (colors: string[]) => {
            context.clearRect(0, 0, 1, 1);
            for (const color of colors) {
              context.fillStyle = color;
              context.fillRect(0, 0, 1, 1);
            }
            return Array.from(context.getImageData(0, 0, 1, 1).data);
          };
          const layers: string[] = [];
          for (let node: Element | null = element; node; node = node.parentElement) {
            layers.unshift(getComputedStyle(node).backgroundColor);
          }
          return {
            background: paint(layers),
            text: paint([...layers, getComputedStyle(element).color]),
          };
        });
        expect(contrastRatio(pixels.background, pixels.text)).toBeGreaterThanOrEqual(4.5);
      });
    }
  });
});
