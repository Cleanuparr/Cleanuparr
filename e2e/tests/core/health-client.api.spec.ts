import { randomUUID } from 'node:crypto';
import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { DownloadClientStubs } from '../helpers/mocks';

interface HealthBody {
  clientId: string;
  clientName: string;
  clientTypeName: string;
  isHealthy: boolean;
  errorMessage?: string;
  lastChecked: string;
}

test.describe('Core: single client health', () => {
  test('POST /api/health/check/{id} checks the client and GET /api/health/{id} returns the cached status', async ({
    api,
    mocks,
  }) => {
    const name = `health-single-${Date.now()}`;
    const created = await api.downloadClient.create(
      buildDownloadClientPayload('qbittorrent', {
        name,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'admin',
      }),
    );
    expect(created.status).toBeLessThan(300);
    const client = await created.json();

    try {
      await mocks.downloadClient.stubMany([
        DownloadClientStubs.qbitLoginOkStub(),
        DownloadClientStubs.qbitVersionStub(),
        DownloadClientStubs.qbitTorrentsStub(),
      ]);

      const check = await api.client.post(`/api/health/check/${client.id}`);
      expect(check.status).toBe(200);
      const status: HealthBody = await check.json();
      expect(status.clientId).toBe(client.id);
      expect(status.clientName).toBe(name);
      expect(status.clientTypeName).toBe('qBittorrent');
      expect(status.isHealthy).toBe(true);
      expect(status.lastChecked).toEqual(expect.any(String));

      const fetched = await api.client.get(`/api/health/${client.id}`);
      expect(fetched.status).toBe(200);
      const cached: HealthBody = await fetched.json();
      expect(cached.clientId).toBe(client.id);
      expect(cached.clientName).toBe(name);
      expect(cached.isHealthy).toBe(true);
    } finally {
      await api.downloadClient.delete(client.id);
    }
  });

  test('an unknown client id returns 404 on GET and a not-found health status on check', async ({ api }) => {
    const unknownId = randomUUID();

    const get = await api.client.get(`/api/health/${unknownId}`);
    expect(get.status).toBe(404);
    const problem: { detail?: string } = await get.json();
    expect(problem.detail).toContain('not found');

    try {
      const check = await api.client.post(`/api/health/check/${unknownId}`);
      expect(check.status).toBe(200);
      const status: HealthBody = await check.json();
      expect(status.clientId).toBe(unknownId);
      expect(status.isHealthy).toBe(false);
      expect(status.errorMessage).toBe('Client not found in configuration');
      expect(status.lastChecked).toEqual(expect.any(String));
    } finally {
      // A full sweep drops the cached unhealthy status, which degrades readiness.
      await api.health.checkAll();
    }
  });
});
