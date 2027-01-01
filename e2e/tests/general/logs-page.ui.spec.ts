import { randomUUID } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import type { Page } from '@playwright/test';
import { test, expect } from '../fixtures/base';
import { runCleanup } from '../helpers/download-cleaner';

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
});
