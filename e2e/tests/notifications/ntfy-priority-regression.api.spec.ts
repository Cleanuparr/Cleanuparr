import { randomUUID } from 'node:crypto';
import { test, expect, TEST_CONFIG } from '../fixtures/base';

interface NtfyBody {
  topic: string;
  title: string;
  priority: number;
}

test.describe('Notifications: ntfy priority from configuration', () => {
  test('sends the configured priority regardless of event severity', async ({ api, mocks }) => {
    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const lowPath = `/ntfy-low-${suffix}`;
    const highPath = `/ntfy-high-${suffix}`;
    const providerIds: string[] = [];
    const arrName = `ntfy-priority-arr-${suffix}`;

    await mocks.notify.stubMany([
      { request: { method: 'POST', urlPath: lowPath }, response: { status: 200 } },
      { request: { method: 'POST', urlPath: highPath }, response: { status: 200 } },
    ]);

    let instanceId: string | undefined;

    try {
      for (const [path, priority, label] of [
        [lowPath, 'Low', 'low'],
        [highPath, 'High', 'high'],
      ] as const) {
        const created = await api.notifications.create('ntfy', {
          name: `ntfy-priority-${label}-${suffix}`,
          serverUrl: `${TEST_CONFIG.mocks.notifyUrl}${path}`,
          topics: ['e2e-priority'],
          authenticationType: 'None',
          priority,
          tags: [],
          isEnabled: true,
          onArrUnreachable: true,
        });
        const createdBody = await created.text();
        expect(created.status, `create ntfy provider: ${created.status} ${createdBody}`).toBeLessThan(300);
        providerIds.push((JSON.parse(createdBody) as { id: string }).id);
      }

      // Created last, so a health sweep cannot report it before the providers exist.
      const arrCreate = await api.arr.createInstance('radarr', {
        name: arrName,
        url: 'http://localhost:1',
        apiKey: 'ntfy-priority-key',
        version: 3,
        enabled: true,
      });
      expect(arrCreate.status).toBeLessThan(300);
      instanceId = ((await arrCreate.json()) as { id: string }).id;

      const check = await api.health.checkAll();
      expect(check.status).toBe(200);

      await expect
        .poll(
          async () => {
            const low = await mocks.notify.findRequests({ method: 'POST', urlPath: lowPath });
            const high = await mocks.notify.findRequests({ method: 'POST', urlPath: highPath });
            return low.length > 0 && high.length > 0;
          },
          { timeout: 20_000, intervals: [200] },
        )
        .toBe(true);

      const lowRequest = (await mocks.notify.findRequests({ method: 'POST', urlPath: lowPath }))[0];
      const highRequest = (await mocks.notify.findRequests({ method: 'POST', urlPath: highPath }))[0];
      const lowBody: NtfyBody = JSON.parse(lowRequest.body ?? '{}');
      const highBody: NtfyBody = JSON.parse(highRequest.body ?? '{}');

      expect(lowBody.topic).toBe('e2e-priority');
      expect(lowBody.title).toBe('Media manager unreachable');
      expect(lowBody.priority).toBe(2);
      expect(highBody.priority).toBe(4);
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
