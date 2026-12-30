import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { ArrStubs, DownloadClientStubs } from '../helpers/mocks';

test.describe('Core: health endpoints', () => {
  test('GET /health returns liveness payload (anonymous)', async ({ anonymousApi }) => {
    const res = await anonymousApi.health.liveness();
    expect(res.status).toBe(200);
    expect(res.headers.get('content-type')).toContain('text/plain');
    expect((await res.text()).trim()).toBe('healthy');
  });

  test('GET /health/ready returns readiness payload (anonymous)', async ({ anonymousApi }) => {
    const res = await anonymousApi.health.readiness();
    expect(res.status).toBe(200);
    expect(res.headers.get('content-type')).toContain('text/plain');
    expect((await res.text()).trim()).toBe('healthy');
  });

  test('health paths ignore trailing slashes and letter case (anonymous)', async ({ anonymousApi }) => {
    for (const path of ['/health/', '/HEALTH', '/health/ready/', '/HeAlTh/ReAdY/']) {
      const res = await anonymousApi.client.get(path);
      expect(res.status, path).toBe(200);
      expect(res.headers.get('content-type'), path).toContain('text/plain');
      expect((await res.text()).trim(), path).toBe('healthy');
    }
  });

  test('GET /health/detailed returns full health info', async ({ api }) => {
    await api.health.checkAll();

    const res = await api.health.detailed();
    expect(res.status).toBe(200);
    const body = await res.json();

    expect(body.status).toBe('healthy');
    expect(typeof body.timestamp).toBe('string');
    expect(Number.isNaN(Date.parse(body.timestamp))).toBe(false);
    expect(typeof body.totalDuration).toBe('number');
    expect(Object.keys(body.entries).sort()).toEqual([
      'application',
      'database',
      'download_clients',
      'filesystem',
    ]);

    for (const entry of Object.values(body.entries) as Array<{
      status: string;
      description: string;
      duration: number;
      tags: string[];
    }>) {
      expect(entry.status).toBe('healthy');
      expect(typeof entry.description).toBe('string');
      expect(typeof entry.duration).toBe('number');
      expect(Array.isArray(entry.tags)).toBe(true);
    }
    expect(body.entries.application.tags).toEqual(['liveness']);
    expect(body.entries.database.tags).toEqual(['readiness']);
    expect(body.entries.filesystem.tags).toEqual(['readiness']);
    expect(body.entries.download_clients.tags).toEqual(['readiness']);
  });

  test('GET /api/health returns cached download client health map', async ({ api }) => {
    const snapshot = await (await api.health.checkAll()).json();

    const res = await api.health.downloadClients();
    expect(res.status).toBe(200);
    expect(res.headers.get('content-type')).toContain('application/json');
    const body = await res.json();
    expect(Array.isArray(body)).toBe(false);
    expect(body).toEqual(snapshot.clients);
  });

  test('POST /api/health/check triggers full check and caches its result', async ({ api }) => {
    const res = await api.health.triggerCheck();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(typeof body).toBe('object');
    expect(Array.isArray(body)).toBe(false);

    const cached = await (await api.health.downloadClients()).json();
    expect(cached).toEqual(body);
  });

  test('a dead download client is cached, degrades readiness and detailed health, and keeps liveness healthy', async ({
    api,
    anonymousApi,
  }) => {
    const name = `health-dead-client-${Date.now()}`;
    const created = await api.downloadClient.create(
      buildDownloadClientPayload('qbittorrent', {
        name,
        host: 'http://localhost:1',
      }),
    );
    expect(created.status).toBeLessThan(300);
    const client = await created.json();
    let removed = false;

    try {
      const before = await (await api.health.downloadClients()).json();
      expect(before[client.id]).toBeUndefined();

      const trigger = await api.health.triggerCheck();
      expect(trigger.status).toBe(200);
      const checked = await trigger.json();
      expect(checked[client.id]).toMatchObject({
        clientId: client.id,
        clientName: name,
        clientTypeName: 'qBittorrent',
        isHealthy: false,
        errorMessage: expect.any(String),
        lastChecked: expect.any(String),
        responseTime: expect.any(String),
      });

      const cached = await (await api.health.downloadClients()).json();
      expect(cached[client.id]).toMatchObject({
        clientId: client.id,
        clientName: name,
        clientTypeName: 'qBittorrent',
        isHealthy: false,
        errorMessage: expect.any(String),
        lastChecked: expect.any(String),
        responseTime: expect.any(String),
      });

      const liveness = await anonymousApi.health.liveness();
      expect(liveness.status).toBe(200);
      expect((await liveness.text()).trim()).toBe('healthy');

      const readiness = await anonymousApi.health.readiness();
      expect(readiness.status).toBe(503);
      expect((await readiness.text()).trim()).toBe('unhealthy');

      const detailed = await api.health.detailed();
      expect(detailed.status).toBe(503);
      const detailedBody = await detailed.json();
      expect(detailedBody.status).toBe('unhealthy');
      expect(detailedBody.entries.download_clients.status).toBe('unhealthy');
      expect(detailedBody.entries.download_clients.description).toContain('1/1 download clients unhealthy');

      const deleted = await api.downloadClient.delete(client.id);
      expect(deleted.ok, `delete download client: ${deleted.status}`).toBe(true);
      removed = true;
      await api.health.checkAll();

      const recovered = await anonymousApi.health.readiness();
      expect(recovered.status).toBe(200);
      expect((await recovered.text()).trim()).toBe('healthy');
    } finally {
      if (!removed) {
        await api.downloadClient.delete(client.id).catch(() => undefined);
        await api.health.checkAll().catch(() => undefined);
      }
    }
  });

  test('disabled download clients and arr instances stay out of health sweeps', async ({ api, mocks }) => {
    await mocks.downloadClient.stub(DownloadClientStubs.qbitLoginOkStub());
    await mocks.arr.stub(ArrStubs.arrHealthStub());

    const suffix = `${Date.now()}`;
    const createdClients: string[] = [];
    const createdInstances: string[] = [];

    const createClient = async (name: string, host: string, enabled: boolean): Promise<{ id: string }> => {
      const res = await api.downloadClient.create(
        buildDownloadClientPayload('qbittorrent', {
          name,
          host,
          username: 'admin',
          password: 'admin',
          enabled,
        }),
      );
      expect(res.status).toBeLessThan(300);
      const client = await res.json();
      createdClients.push(client.id);
      return client;
    };

    const createInstance = async (name: string, url: string, enabled: boolean): Promise<{ id: string }> => {
      const res = await api.arr.createInstance('radarr', {
        name,
        url,
        apiKey: 'e2e-health-key',
        version: 4,
        enabled,
      });
      expect(res.status).toBeLessThan(300);
      const instance = await res.json();
      createdInstances.push(instance.id);
      return instance;
    };

    try {
      const healthyClient = await createClient(
        `health-enabled-qbit-${suffix}`,
        TEST_CONFIG.mocks.downloadClientUrl,
        true,
      );
      const disabledClient = await createClient(
        `health-disabled-qbit-${suffix}`,
        'http://localhost:1',
        false,
      );
      const healthyInstance = await createInstance(
        `health-enabled-arr-${suffix}`,
        TEST_CONFIG.mocks.arrUrl,
        true,
      );
      const disabledInstance = await createInstance(
        `health-disabled-arr-${suffix}`,
        'http://localhost:1',
        false,
      );

      const check = await api.health.checkAll();
      expect(check.status).toBe(200);
      const body = await check.json();

      expect(body.clients[healthyClient.id]).toMatchObject({
        clientId: healthyClient.id,
        isHealthy: true,
      });
      expect(body.clients[disabledClient.id]).toBeUndefined();
      expect(body.arrs[healthyInstance.id]).toMatchObject({
        instanceId: healthyInstance.id,
        isHealthy: true,
      });
      expect(body.arrs[disabledInstance.id]).toBeUndefined();
    } finally {
      for (const id of createdInstances) {
        await api.arr.deleteInstance('radarr', id).catch(() => undefined);
      }
      for (const id of createdClients) {
        await api.downloadClient.delete(id).catch(() => undefined);
      }
      await api.health.checkAll().catch(() => undefined);
    }
  });

  test('POST /api/health/check-all returns clients and arrs maps', async ({ api }) => {
    const res = await api.health.checkAll();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(typeof body.clients).toBe('object');
    expect(Array.isArray(body.clients)).toBe(false);
    expect(typeof body.arrs).toBe('object');
    expect(Array.isArray(body.arrs)).toBe(false);
  });

  test('POST /api/health/check-all reports a dead arr instance as unhealthy', async ({ api }) => {
    const create = await api.arr.createInstance('radarr', {
      name: 'check-all-dead-e2e',
      url: 'http://localhost:1',
      apiKey: 'e2e-test-key',
      version: 3,
      enabled: true,
    });
    expect(create.status).toBeLessThan(300);
    const instance = await create.json();

    try {
      const body = await (await api.health.checkAll()).json();
      const status = body.arrs[instance.id];
      expect(status.instanceId).toBe(instance.id);
      expect(status.instanceName).toBe('check-all-dead-e2e');
      expect(status.isHealthy).toBe(false);
      expect(status.errorMessage).toBeTruthy();
      expect(typeof status.lastChecked).toBe('string');
    } finally {
      await api.arr.deleteInstance('radarr', instance.id);
    }
  });

  test('POST /api/health/check-all requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.health.checkAll();
    expect(res.status).toBe(401);
  });

  test('GET /api/health requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.health.downloadClients();
    expect(res.status).toBe(401);
  });
});
