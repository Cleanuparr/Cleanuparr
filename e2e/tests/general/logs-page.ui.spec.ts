import { randomUUID } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import type { Page, Route } from '@playwright/test';
import { test, expect } from '../fixtures/base';
import { runCleanup } from '../helpers/download-cleaner';

function inlineJson(route: Route, data: unknown): Promise<void> {
  return route.fulfill({
    status: 200,
    contentType: 'application/json',
    body: JSON.stringify(data),
  });
}

function signalRPayload(payload: unknown): string {
  return `${JSON.stringify(payload)}\u001e`;
}

async function mockLogsHub(page: Page, logs: unknown[]): Promise<void> {
  await page.route(/\/api\/hubs\/app\/negotiate/, (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        negotiateVersion: 1,
        connectionId: 'logs-e2e',
        connectionToken: 'logs-e2e',
        availableTransports: [{ transport: 'WebSockets', transferFormats: ['Text', 'Binary'] }],
      }),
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
            ws.send(signalRPayload({ type: 1, target: 'EventsReceived', arguments: [[]] }));
            break;
          case 'GetRecentManualEvents':
            ws.send(signalRPayload({ type: 1, target: 'ManualEventsReceived', arguments: [[]] }));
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
}

test.describe('General: logs page', () => {
  test('shows a log line, hides it with the search filter and shows the empty state', async ({ api, authenticatedPage }, testInfo) => {
    const original = await api.general.getJsonConfig();
    const originalLog = original.log as Record<string, unknown>;
    const currentLevel = String(originalLog.level).toLowerCase();
    const targetLevel = currentLevel === 'debug' ? 'warning' : 'debug';
    const expectedMessage = `Setting global log level to ${targetLevel === 'debug' ? 'Debug' : 'Warning'}`;

    try {
      await authenticatedPage.goto('/logs');
      await expect(
        authenticatedPage.getByRole('heading', { name: 'Logs', exact: true }),
      ).toBeVisible();

      await api.general.patch({
        log: { ...originalLog, level: targetLevel },
      });

      const message = authenticatedPage
        .locator('.log-entry__message')
        .filter({ hasText: expectedMessage });
      await expect(message.first()).toBeVisible({ timeout: 15_000 });

      const search = authenticatedPage.getByRole('searchbox', { name: 'Search logs...' });
      await search.fill(`no-such-log-${Date.now()}-${randomUUID().slice(0, 8)}`);

      await expect(message).toHaveCount(0);
      await expect(
        authenticatedPage.locator('app-empty-state').filter({ hasText: 'No logs' }),
      ).toBeVisible();
    } finally {
      await runCleanup(testInfo, [() => api.general.patch(original)]);
    }
  });

  test('downloads the logs csv with commas and quotes inside their columns', async ({ authenticatedPage }) => {
    const logs = [
      {
        timestamp: '2026-07-30T12:00:00Z',
        level: 'Error',
        message: 'Stalled, "quoted" release',
        exception: 'trace, "detail"',
        category: 'QueueCleaner',
        jobName: 'QueueCleaner',
        instanceName: 'Sonarr, "Main"',
        downloadClientType: 'qBittorrent',
        downloadClientName: 'Seed, "box"',
        jobRunId: 'run-csv',
      },
    ];
    await mockLogsHub(authenticatedPage, logs);

    await authenticatedPage.goto('/logs');
    await expect(authenticatedPage.locator('.log-entry__message').filter({ hasText: 'Stalled, "quoted" release' })).toBeVisible();

    await authenticatedPage.getByRole('button', { name: 'Actions', exact: true }).click();
    const downloadPromise = authenticatedPage.waitForEvent('download');
    await authenticatedPage.getByRole('button', { name: 'Export as CSV', exact: true }).click();
    const download = await downloadPromise;

    expect(download.suggestedFilename()).toBe('cleanuparr-logs.csv');
    const path = await download.path();
    expect(path).not.toBeNull();
    const content = await readFile(path!, 'utf8');
    const lines = content.split('\n');
    expect(lines).toHaveLength(2);
    expect(lines[0]).toBe(
      '"Timestamp","Level","Category","Message","Exception","JobName","InstanceName","DownloadClientType","DownloadClientName","JobRunId"',
    );
    expect(lines[1]).toBe(
      '"2026-07-30T12:00:00Z","Error","QueueCleaner","Stalled, ""quoted"" release","trace, ""detail""","QueueCleaner","Sonarr, ""Main""","qBittorrent","Seed, ""box""","run-csv"',
    );
  });

  test('keeps the job run filter in the address across links, reloads, clearing and Back', async ({ authenticatedPage }) => {
    const event = {
      id: 'e2e-run-link',
      timestamp: '2026-07-30T12:00:00Z',
      eventType: 'StalledStrike',
      message: 'run link event',
      severity: 'Warning',
      isDryRun: false,
      jobRunId: 'run-a',
    };
    const logs = [
      { timestamp: '2026-07-30T12:00:00Z', level: 'Information', message: 'run a log', jobRunId: 'run-a' },
      { timestamp: '2026-07-30T11:00:00Z', level: 'Information', message: 'run b log', jobRunId: 'run-b' },
    ];
    await mockLogsHub(authenticatedPage, logs);
    await authenticatedPage.route(/\/api\/events(\/|\?|$)/, (route) => {
      const path = new URL(route.request().url()).pathname;
      if (path === '/api/events') {
        return inlineJson(route, { items: [event], page: 1, pageSize: 50, totalCount: 1, totalPages: 1 });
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
    const eventRow = authenticatedPage.locator('.event-row').filter({ hasText: 'run link event' });
    await expect(eventRow).toHaveCount(1);
    await eventRow.locator('.event-row__main').click();
    await eventRow.getByRole('link', { name: 'View Logs' }).click();
    await expect(authenticatedPage).toHaveURL(/\/logs\?jobRunId=run-a$/);
    const activeFilter = authenticatedPage.locator('.active-filter');
    const runALog = authenticatedPage.locator('.log-entry__message').filter({ hasText: 'run a log' });
    const runBLog = authenticatedPage.locator('.log-entry__message').filter({ hasText: 'run b log' });
    await expect(activeFilter).toContainText('run-a');
    await expect(runALog).toBeVisible();
    await expect(runBLog).toHaveCount(0);

    await authenticatedPage.reload();
    await expect(activeFilter).toContainText('run-a');
    await expect(runALog).toBeVisible();
    await expect(runBLog).toHaveCount(0);

    await activeFilter.getByRole('button', { name: 'Clear filter' }).click();
    await expect(authenticatedPage).not.toHaveURL(/jobRunId=/);
    await expect(activeFilter).toHaveCount(0);
    await expect(runBLog).toBeVisible();
    await expect(runALog).toBeVisible();

    await authenticatedPage.reload();
    await expect(activeFilter).toHaveCount(0);
    await expect(runALog).toBeVisible();
    await expect(runBLog).toBeVisible();

    const runBRow = authenticatedPage.locator('.log-entry').filter({ hasText: 'run b log' });
    await runBRow.locator('.log-entry__row').click();
    await runBRow.locator('.log-entry__run-id').click();
    await expect(authenticatedPage).toHaveURL(/\/logs\?jobRunId=run-b$/);
    await expect(activeFilter).toContainText('run-b');
    await expect(runBLog).toBeVisible();
    await expect(runALog).toHaveCount(0);

    await authenticatedPage.goBack();
    await expect(authenticatedPage).not.toHaveURL(/jobRunId=/);
    await expect(activeFilter).toHaveCount(0);
    await expect(runALog).toBeVisible();
    await expect(runBLog).toBeVisible();
  });
});
