import { randomUUID } from 'node:crypto';
import { test, expect, TEST_CONFIG } from '../fixtures/base';
import type { WireMockClient } from '../helpers/mocks';

interface WebhookPayload {
  eventType: string;
  title: string;
  data: Record<string, string>;
}

test.describe('Notifications: provider event filtering', () => {
  test('a disabled provider and an unsubscribed provider send nothing while the subscribed provider gets the event', async ({
    api,
    mocks,
  }) => {
    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const name = `filter-radarr-${suffix}`;
    const baseUrl = TEST_CONFIG.mocks.notifyUrl;
    const controlPath = `/hook-control-${suffix}`;
    const disabledPath = `/hook-disabled-${suffix}`;
    const eventOffPath = `/hook-event-off-${suffix}`;
    const providerIds: string[] = [];

    async function createProvider(path: string, options: { isEnabled: boolean; onArrUnreachable: boolean; eventName: string }): Promise<string> {
      const res = await api.notifications.create('webhook', {
        name: `filter-${options.eventName}-${suffix}`,
        url: `${baseUrl}${path}`,
        method: 'Post',
        headers: [],
        isEnabled: options.isEnabled,
        onArrUnreachable: options.onArrUnreachable,
        onFailedImportStrike: !options.onArrUnreachable,
      });
      expect(res.status).toBeLessThan(300);
      providerIds.push((await res.json()).id);
      return providerIds[providerIds.length - 1];
    }

    await mocks.notify.stubMany([
      {
        request: { method: 'POST', urlPath: controlPath },
        response: { status: 200, fixedDelayMilliseconds: 500 },
      },
      { request: { method: 'POST', urlPath: disabledPath }, response: { status: 200 } },
      { request: { method: 'POST', urlPath: eventOffPath }, response: { status: 200 } },
    ]);

    let instanceId: string | undefined;

    try {
      await createProvider(controlPath, { isEnabled: true, onArrUnreachable: true, eventName: 'control' });
      await createProvider(disabledPath, { isEnabled: false, onArrUnreachable: true, eventName: 'disabled' });
      await createProvider(eventOffPath, { isEnabled: true, onArrUnreachable: false, eventName: 'event-off' });

      // Created last, so a health sweep cannot report it before the providers exist.
      const created = await api.arr.createInstance('radarr', {
        name,
        url: 'http://localhost:1',
        apiKey: 'e2e-filter-key',
        version: 3,
        enabled: true,
      });
      expect(created.status).toBeLessThan(300);
      instanceId = ((await created.json()) as { id: string }).id;

      const check = await api.health.checkAll();
      expect(check.status).toBe(200);

      await expect
        .poll(
          async () => {
            const entries = await mocks.notify.requests();
            return entries.some((entry) => {
              const path = new URL(entry.request.absoluteUrl).pathname;
              const response = (entry as { response?: { status?: number } }).response;
              return path === controlPath && response?.status === 200;
            });
          },
          { timeout: 20_000, intervals: [200] },
        )
        .toBe(true);

      const controlRequests = await mocks.notify.findRequests({ method: 'POST', urlPath: controlPath });
      expect(controlRequests).toHaveLength(1);
      const payload: WebhookPayload = JSON.parse(controlRequests[0].body ?? '{}');
      expect(payload.eventType).toBe('arrUnreachable');
      expect(payload.title).toBe('Media manager unreachable');
      expect(payload.data.instance).toBe(name);

      expect(await countRequests(mocks.notify, disabledPath)).toBe(0);
      expect(await countRequests(mocks.notify, eventOffPath)).toBe(0);
    } finally {
      for (const id of providerIds) {
        await api.notifications.delete(id);
      }
      if (instanceId) {
        await api.arr.deleteInstance('radarr', instanceId);
      }
    }
  });
});

async function countRequests(notify: WireMockClient, path: string): Promise<number> {
  return (await notify.findRequests({ method: 'POST', urlPath: path })).length;
}
