import type { Page, WebSocketRoute } from '@playwright/test';
import { test, expect } from '../fixtures/base';

interface ManualEventPayload {
  id: string;
  timestamp: string;
  message: string;
  severity: string;
  isResolved: boolean;
  isDryRun: boolean;
}

interface HubMock {
  ready(): Promise<void>;
  push(target: string, ...args: unknown[]): void;
  close(): void;
}

const STATS = {
  events: { total: 0, byType: {}, bySeverity: {} },
  strikes: { total: 0, byType: {}, recovered: 0 },
  removals: { total: 0, byReason: {} },
  cleaned: { total: 0, byReason: {} },
  searches: { total: 0, completed: 0, failed: 0, grabbed: 0, byReason: {} },
  jobs: { total: 0, completed: 0, failed: 0, byType: {} },
  timeframeHours: 24,
  generatedAt: '2026-12-30T12:00:00Z',
};

function manualEvent(id: string, timestamp: string, message: string): ManualEventPayload {
  return { id, timestamp, message, severity: 'Warning', isResolved: false, isDryRun: false };
}

function signalRPayload(payload: unknown): string {
  return `${JSON.stringify(payload)}\u001e`;
}

function json(route: Parameters<Parameters<Page['route']>[1]>[0], body: unknown, status = 200): Promise<void> {
  return route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) });
}

async function mockShell(
  page: Page,
  timeline: () => { status?: number; body: unknown } = () => ({ body: [] }),
): Promise<void> {
  await page.route((url) => url.pathname === '/api/configuration/general', (route) =>
    json(route, { displaySupportBanner: false, dryRun: false }),
  );
  await page.route((url) => url.pathname === '/api/v2/stats', (route) => json(route, STATS));
  await page.route((url) => url.pathname === '/api/v2/stats/timeline', (route) => {
    const reply = timeline();
    return json(route, reply.body, reply.status ?? 200);
  });
  await page.route(/\/api\/hubs\/app\/negotiate/, (route) =>
    json(route, {
      negotiateVersion: 1,
      connectionId: 'dashboard-e2e',
      connectionToken: 'dashboard-e2e',
      availableTransports: [{ transport: 'WebSockets', transferFormats: ['Text', 'Binary'] }],
    }),
  );
}

async function mockHub(
  page: Page,
  onInvocation?: (target: string, args: unknown[]) => void,
): Promise<HubMock> {
  let active: WebSocketRoute | null = null;
  let subscribed = false;
  await page.routeWebSocket(/\/api\/hubs\/app/, (ws) => {
    active = ws;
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
        const target = parsed.target;
        if (parsed.type !== 1 || typeof target !== 'string') {
          continue;
        }
        if (typeof parsed.invocationId === 'string') {
          ws.send(signalRPayload({ type: 3, invocationId: parsed.invocationId, result: null }));
        }
        const args = Array.isArray(parsed.arguments) ? (parsed.arguments as unknown[]) : [];
        onInvocation?.(target, args);
        switch (target) {
          case 'GetRecentLogs':
            ws.send(signalRPayload({ type: 1, target: 'LogsReceived', arguments: [[]] }));
            break;
          case 'GetRecentEvents':
            ws.send(signalRPayload({ type: 1, target: 'EventsReceived', arguments: [[]] }));
            break;
          case 'GetRecentStrikes':
            ws.send(signalRPayload({ type: 1, target: 'StrikesReceived', arguments: [[]] }));
            break;
          case 'GetJobStatus':
            subscribed = true;
            ws.send(signalRPayload({ type: 1, target: 'JobsStatusUpdate', arguments: [[]] }));
            break;
        }
      }
    });
  });
  return {
    ready: () => expect.poll(() => subscribed).toBe(true),
    push: (target, ...args) => {
      if (!active) {
        throw new Error('no active hub socket');
      }
      active.send(signalRPayload({ type: 1, target, arguments: args }));
    },
    close: () => {
      active?.close();
    },
  };
}

test.describe('Core: dashboard manual events', () => {
  test('dismisses the shown event after a newer one arrives', async ({ authenticatedPage: page }) => {
    const initial = [
      manualEvent('shown', '2026-12-30T10:00:00Z', 'Shown event'),
      manualEvent('older', '2026-12-30T09:00:00Z', 'Older event'),
    ];
    await mockShell(page);
    await page.route(
      (url) => url.pathname === '/api/manualevents',
      (route) =>
        json(route, {
          items: initial,
          page: 1,
          pageSize: 20,
          totalCount: initial.length,
          totalPages: 1,
        }),
    );
    let resolvedId = '';
    await page.route(
      (url) => url.pathname.endsWith('/resolve'),
      (route) => {
        const match = /\/api\/manualevents\/([^/]+)\/resolve$/.exec(new URL(route.request().url()).pathname);
        resolvedId = match ? decodeURIComponent(match[1]) : '';
        return json(route, {});
      },
    );
    const hub = await mockHub(page);
    await page.goto('/dashboard');

    const banner = page.locator('.manual-event');
    await expect(banner.locator('.manual-event__message')).toContainText('Shown event');
    await expect(banner.locator('.manual-event__counter')).toHaveText('1 of 2');
    await hub.ready();

    hub.push('ManualEventReceived', manualEvent('newer', '2026-12-30T11:00:00Z', 'Newer event'));
    await expect(banner.locator('.manual-event__counter')).toHaveText('2 of 3');
    await expect(banner.locator('.manual-event__message')).toContainText('Shown event');

    await banner.getByRole('button', { name: 'Dismiss', exact: true }).click();
    await expect.poll(() => resolvedId).toBe('shown');
  });

  test('reloads pending actions after the connection returns', async ({ authenticatedPage: page }) => {
    test.setTimeout(60_000);
    let events = [manualEvent('old', '2026-12-30T10:00:00Z', 'Old event')];
    let listRequests = 0;
    await mockShell(page);
    await page.route(
      (url) => url.pathname === '/api/manualevents',
      (route) => {
        listRequests += 1;
        return json(route, {
          items: events,
          page: 1,
          pageSize: 500,
          totalCount: events.length,
          totalPages: 1,
        });
      },
    );
    const hub = await mockHub(page);
    await page.goto('/dashboard');

    const banner = page.locator('.manual-event');
    await expect(banner.locator('.manual-event__message')).toContainText('Old event');
    await expect.poll(() => listRequests).toBe(1);
    await hub.ready();

    hub.close();
    events = [manualEvent('fresh', '2026-12-30T11:00:00Z', 'Fresh event')];
    await expect.poll(() => listRequests, { timeout: 25_000 }).toBe(2);
    await expect(banner.locator('.manual-event__message')).toContainText('Fresh event');
    await expect(banner.locator('.manual-event__message')).not.toContainText('Old event');
  });

  test('shows a chart error and retries only the timeline', async ({ authenticatedPage: page }) => {
    let failTimeline = true;
    let timelineRequests = 0;
    let statsRequests = 0;
    page.on('request', (request) => {
      if (new URL(request.url()).pathname === '/api/v2/stats') {
        statsRequests += 1;
      }
    });
    await mockShell(page, () => {
      timelineRequests += 1;
      return failTimeline
        ? { status: 500, body: { message: 'boom' } }
        : { body: [{ date: '2026-12-30T10:00:00Z', count: 3 }] };
    });
    await mockHub(page);
    await page.goto('/dashboard');

    const error = page.locator('.stats__spark .stats__error');
    await expect(page.locator('.stats__tile')).toHaveCount(5);
    await expect(error).toContainText("Couldn't load the activity chart.");
    await expect(page.locator('.stats__spark-empty')).toHaveCount(0);

    failTimeline = false;
    await error.getByRole('button', { name: 'Retry', exact: true }).click();
    await expect.poll(() => timelineRequests).toBe(2);
    await expect(error).toHaveCount(0);
    expect(statsRequests).toBe(1);
  });
});
