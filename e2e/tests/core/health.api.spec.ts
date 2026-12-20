import { test, expect } from '../fixtures/base';

test.describe('Core — health endpoints', () => {
  test('GET /health returns liveness payload (anonymous)', async ({ anonymousApi }) => {
    const res = await anonymousApi.health.liveness();
    expect(res.status).toBe(200);
    const body = await res.text();
    expect(body.length).toBeGreaterThan(0);
  });

  test('GET /health/ready returns readiness payload (anonymous)', async ({ anonymousApi }) => {
    const res = await anonymousApi.health.readiness();
    expect(res.status).toBe(200);
  });

  test('GET /health/detailed returns full health info', async ({ api }) => {
    const res = await api.health.detailed();
    expect(res.status).toBe(200);
  });

  test('GET /api/health returns download client health array', async ({ api }) => {
    const res = await api.health.downloadClients();
    expect(res.status).toBe(200);
  });

  test('POST /api/health/check triggers full check', async ({ api }) => {
    const res = await api.health.triggerCheck();
    expect(res.status).toBeLessThan(300);
  });

  test('POST /api/health/check-all returns clients and arrs maps', async ({ api }) => {
    const res = await api.health.checkAll();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(typeof body.clients).toBe('object');
    expect(typeof body.arrs).toBe('object');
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
