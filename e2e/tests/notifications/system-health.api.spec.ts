import { test, expect, TEST_CONFIG } from '../fixtures/base';
import type { CleanuparrApi } from '../helpers/api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { ArrStubs, DownloadClientStubs, NotificationStubs, type WireMockClient } from '../helpers/mocks';

const DEAD_URL = 'http://localhost:1';

interface WebhookPayload {
  eventType: string;
  title: string;
  data: Record<string, string>;
}

async function createHealthWebhook(api: CleanuparrApi): Promise<string> {
  const res = await api.notifications.create('webhook', {
    name: 'system-health-e2e',
    url: `${TEST_CONFIG.mocks.notifyUrl}/hook`,
    method: 'Post',
    headers: [],
    onArrUnreachable: true,
    onDownloadClientUnreachable: true,
  });
  expect(res.status).toBeLessThan(300);
  return (await res.json()).id;
}

async function payloadsFor(notify: WireMockClient, eventType: string, key: string, name: string): Promise<WebhookPayload[]> {
  const requests = await notify.findRequests({ method: 'POST', urlPath: '/hook' });
  return requests
    .map((r) => JSON.parse(r.body ?? '{}') as WebhookPayload)
    .filter((p) => p.eventType === eventType && p.data?.[key] === name);
}

test.describe('Notifications: system health', () => {
  test('arr outage and recovery each send one webhook', async ({ api, mocks }) => {
    const name = 'health-radarr-e2e';
    const providerId = await createHealthWebhook(api);
    await mocks.notify.stub(NotificationStubs.webhookStub());

    const create = await api.arr.createInstance('radarr', {
      name,
      url: DEAD_URL,
      apiKey: 'e2e-test-key',
      version: 3,
      enabled: true,
    });
    expect(create.status).toBeLessThan(300);
    const instance = await create.json();

    try {
      const down = await (await api.health.checkAll()).json();
      expect(down.arrs[instance.id]).toMatchObject({ instanceName: name, instanceType: 'Radarr', isHealthy: false });

      await expect.poll(async () => (await payloadsFor(mocks.notify, 'arrUnreachable', 'instance', name)).length).toBe(1);
      const [unreachable] = await payloadsFor(mocks.notify, 'arrUnreachable', 'instance', name);
      expect(unreachable.title).toBe('Media manager unreachable');
      expect(Object.keys(unreachable.data)).toEqual(expect.arrayContaining(['instance', 'instanceType', 'lastChecked', 'error']));

      const stats = await (await api.stats.get()).json();
      const cached = stats.health.arrInstances.find((a: { id: string }) => a.id === instance.id);
      expect(cached).toMatchObject({ isHealthy: false, name });
      expect(stats.events.byType.ArrUnreachable).toBeGreaterThanOrEqual(1);

      // A second failed check must not notify again.
      await api.health.checkAll();
      await new Promise((r) => setTimeout(r, 1_000));
      expect(await payloadsFor(mocks.notify, 'arrUnreachable', 'instance', name)).toHaveLength(1);

      await mocks.arr.stub(ArrStubs.arrHealthStub());
      const update = await api.arr.updateInstance('radarr', instance.id, {
        name,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: 'e2e-test-key',
        version: 3,
        enabled: true,
      });
      expect(update.ok).toBe(true);

      const up = await (await api.health.checkAll()).json();
      expect(up.arrs[instance.id].isHealthy).toBe(true);

      await expect.poll(async () => (await payloadsFor(mocks.notify, 'arrUnreachable', 'instance', name)).length).toBe(2);
      const recovered = (await payloadsFor(mocks.notify, 'arrUnreachable', 'instance', name)).filter(
        (p) => p.title === 'Media manager recovered',
      );
      expect(recovered).toHaveLength(1);
      expect((await (await api.stats.get()).json()).events.byType.ArrRecovered).toBeGreaterThanOrEqual(1);
    } finally {
      await api.arr.deleteInstance('radarr', instance.id);
      await api.notifications.delete(providerId);
    }
  });

  test('download client outage and recovery each send one webhook', async ({ api, mocks }) => {
    const name = 'health-qbit-e2e';
    const providerId = await createHealthWebhook(api);
    await mocks.notify.stub(NotificationStubs.webhookStub());

    const create = await api.downloadClient.create(
      buildDownloadClientPayload('qbittorrent', { name, host: DEAD_URL, username: 'admin', password: 'admin' }),
    );
    expect(create.status).toBeLessThan(300);
    const client = await create.json();

    try {
      const down = await (await api.health.checkAll()).json();
      expect(down.clients[client.id]).toMatchObject({ clientName: name, isHealthy: false });

      await expect.poll(async () => (await payloadsFor(mocks.notify, 'downloadClientUnreachable', 'client', name)).length).toBe(1);
      const [unreachable] = await payloadsFor(mocks.notify, 'downloadClientUnreachable', 'client', name);
      expect(unreachable.title).toBe('Download client unreachable');
      expect(Object.keys(unreachable.data)).toEqual(expect.arrayContaining(['client', 'clientType', 'lastChecked', 'error']));

      const stats = await (await api.stats.get()).json();
      expect(stats.events.byType.DownloadClientUnreachable).toBeGreaterThanOrEqual(1);

      await mocks.downloadClient.stubMany([
        DownloadClientStubs.qbitLoginOkStub(),
        DownloadClientStubs.qbitVersionStub(),
        DownloadClientStubs.qbitTorrentsStub(),
      ]);
      const update = await api.downloadClient.update(
        client.id,
        buildDownloadClientPayload('qbittorrent', {
          name,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          username: 'admin',
          password: 'admin',
        }),
      );
      expect(update.ok).toBe(true);

      const up = await (await api.health.checkAll()).json();
      expect(up.clients[client.id].isHealthy).toBe(true);

      await expect.poll(async () => (await payloadsFor(mocks.notify, 'downloadClientUnreachable', 'client', name)).length).toBe(2);
      const recovered = (await payloadsFor(mocks.notify, 'downloadClientUnreachable', 'client', name)).filter(
        (p) => p.title === 'Download client recovered',
      );
      expect(recovered).toHaveLength(1);
      expect((await (await api.stats.get()).json()).events.byType.DownloadClientRecovered).toBeGreaterThanOrEqual(1);
    } finally {
      await api.downloadClient.delete(client.id);
      await api.notifications.delete(providerId);
    }
  });
});
