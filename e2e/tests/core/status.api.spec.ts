import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { ArrStubs } from '../helpers/mocks';

const ARR_TYPES = [
  'Sonarr',
  'Radarr',
  'Lidarr',
  'Readarr',
  'Whisparr',
  'Sportarr',
  'LazyLibrarian',
  'Chaptarr',
];

test.describe('Core: status', () => {
  test('GET /api/status returns system info', async ({ api }) => {
    const res = await api.status.system();
    expect(res.status).toBe(200);
    const body = await res.json();

    expect(body.application).toMatchObject({
      version: expect.any(String),
      startTime: expect.any(String),
      upTime: expect.any(String),
      memoryUsageMB: expect.any(Number),
      processorTime: expect.any(String),
    });
    expect(body.application.version.length).toBeGreaterThan(0);
    expect(Number.isNaN(Date.parse(body.application.startTime))).toBe(false);
    expect(body.application.memoryUsageMB).toBeGreaterThan(0);

    expect(Object.keys(body.mediaManagers).sort()).toEqual([...ARR_TYPES].sort());
    for (const type of ARR_TYPES) {
      expect(typeof body.mediaManagers[type].instanceCount).toBe('number');
    }

    const before = body.mediaManagers.Radarr.instanceCount;
    const create = await api.arr.createInstance('radarr', {
      name: 'status-count-e2e',
      url: 'http://localhost:1',
      apiKey: 'e2e-status-key',
      version: 4,
      enabled: false,
    });
    expect(create.status).toBeLessThan(300);
    const instance = await create.json();

    try {
      const after = await (await api.status.system()).json();
      expect(after.mediaManagers.Radarr.instanceCount).toBe(before + 1);
    } finally {
      await api.arr.deleteInstance('radarr', instance.id);
    }
  });

  test('GET /api/status/download-client reports connectivity from enabled state', async ({ api }) => {
    const suffix = `${Date.now()}`;
    const created: Array<{ id: string }> = [];
    const enabled = await api.downloadClient.create(
      buildDownloadClientPayload('qbittorrent', {
        name: `status-enabled-qbit-${suffix}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'admin',
        enabled: true,
      }),
    );
    expect(enabled.status).toBeLessThan(300);
    created.push(await enabled.json());
    const disabled = await api.downloadClient.create(
      buildDownloadClientPayload('qbittorrent', {
        name: `status-disabled-qbit-${suffix}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'admin',
        enabled: false,
      }),
    );
    expect(disabled.status).toBeLessThan(300);
    created.push(await disabled.json());

    try {
      const res = await api.status.downloadClients();
      expect(res.status).toBe(200);
      const body = await res.json();
      expect(Array.isArray(body.Clients)).toBe(true);

      for (const client of body.Clients as Array<{
        id: string;
        name: string;
        type: string;
        host: string;
        enabled: boolean;
        isConnected: boolean;
      }>) {
        expect(typeof client.id).toBe('string');
        expect(typeof client.name).toBe('string');
        expect(typeof client.type).toBe('string');
        expect(typeof client.host).toBe('string');
        expect(client.isConnected).toBe(client.enabled);
      }

      const enabledStatus = body.Clients.find((c: { id: string }) => c.id === created[0].id);
      expect(enabledStatus).toMatchObject({
        id: created[0].id,
        name: `status-enabled-qbit-${suffix}`,
        type: 'qBittorrent',
        enabled: true,
        isConnected: true,
      });

      const disabledStatus = body.Clients.find((c: { id: string }) => c.id === created[1].id);
      expect(disabledStatus).toMatchObject({
        id: created[1].id,
        name: `status-disabled-qbit-${suffix}`,
        type: 'qBittorrent',
        enabled: false,
        isConnected: false,
      });
    } finally {
      for (const client of created) {
        await api.downloadClient.delete(client.id).catch(() => undefined);
      }
    }
  });

  test('GET /api/status/arrs probes enabled instances and leaves disabled ones out', async ({ api, mocks }) => {
    await mocks.arr.stub(ArrStubs.arrHealthStub());

    const suffix = `${Date.now()}`;
    const healthyName = `status-healthy-arr-${suffix}`;
    const deadName = `status-dead-arr-${suffix}`;
    const disabledName = `status-disabled-arr-${suffix}`;
    const created: string[] = [];

    const createInstance = async (name: string, url: string, enabled: boolean): Promise<{ id: string }> => {
      const res = await api.arr.createInstance('radarr', {
        name,
        url,
        apiKey: 'e2e-status-key',
        version: 4,
        enabled,
      });
      expect(res.status).toBeLessThan(300);
      const instance = await res.json();
      created.push(instance.id);
      return instance;
    };

    try {
      await createInstance(healthyName, TEST_CONFIG.mocks.arrUrl, true);
      await createInstance(deadName, 'http://localhost:1', true);
      await createInstance(disabledName, 'http://localhost:1', false);

      const res = await api.status.arrs();
      expect(res.status).toBe(200);
      const body = await res.json();
      expect(Object.keys(body).sort()).toEqual([...ARR_TYPES].sort());
      for (const type of ARR_TYPES) {
        expect(Array.isArray(body[type])).toBe(true);
      }

      const radarr = body.Radarr as Array<{ name: string; url: string; isConnected: boolean; message: string }>;
      const healthy = radarr.find((i) => i.name === healthyName);
      expect(healthy).toMatchObject({
        name: healthyName,
        isConnected: true,
        message: 'Successfully connected',
      });
      expect(healthy?.url).toContain('localhost:9100');

      const dead = radarr.find((i) => i.name === deadName);
      expect(dead).toMatchObject({ name: deadName, isConnected: false });
      expect(dead?.message).toContain('Connection failed:');

      expect(radarr.some((i) => i.name === disabledName)).toBe(false);
    } finally {
      for (const id of created) {
        await api.arr.deleteInstance('radarr', id).catch(() => undefined);
      }
    }
  });

  test('GET requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.status.system();
    expect(res.status).toBe(401);
  });
});
