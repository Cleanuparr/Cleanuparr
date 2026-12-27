import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { buildHubConnection, waitForEvent } from '../helpers/api/signalr';
import { expectKeys } from '../helpers/contract';
import { ArrStubs } from '../helpers/mocks';
import { adminTokens } from '../helpers/test-lifecycle';

const HUB_URL = '/api/hubs/health';

function clientPayload(name: string) {
  return buildDownloadClientPayload('qbittorrent', {
    name,
    host: TEST_CONFIG.mocks.downloadClientUrl,
    username: 'admin',
    password: 'admin',
  });
}

test.describe('SignalR health hub', () => {
  test('first sweep of a new client broadcasts HealthStatusChanged', async ({ api }) => {
    const connection = buildHubConnection({
      accessToken: adminTokens().accessToken,
      hubUrl: HUB_URL,
    });
    await connection.start();
    expect(connection.state).toBe('Connected');

    const name = `health-hub-changed-${Date.now()}`;
    let clientId = '';
    try {
      const changed = waitForEvent<Record<string, unknown>>(
        connection,
        'HealthStatusChanged',
        (payload) => payload.clientName === name,
      );
      changed.catch(() => undefined);
      const created = await (await api.downloadClient.create(clientPayload(name))).json();
      clientId = created.id;
      await api.health.triggerCheck();
      const status = await changed;

      expectKeys(status, [
        'clientId', 'clientName', 'clientTypeName', 'errorMessage',
        'isHealthy', 'lastChecked', 'responseTime',
      ]);
      expect(status.clientId).toBe(clientId);
    } finally {
      if (clientId) {
        await api.downloadClient.delete(clientId);
      }
      await connection.stop();
    }
  });

  test('deleting a cached client broadcasts ClientRemoved', async ({ api }) => {
    const connection = buildHubConnection({
      accessToken: adminTokens().accessToken,
      hubUrl: HUB_URL,
    });
    await connection.start();

    try {
      const created = await (await api.downloadClient.create(clientPayload(`health-hub-removed-${Date.now()}`))).json();
      const clientId: string = created.id;

      // Seeds the health cache so the next sweep can prune the entry.
      await api.health.triggerCheck();

      const removed = waitForEvent<string>(connection, 'ClientRemoved', (id) => id === clientId);
      await api.downloadClient.delete(clientId);
      await api.health.triggerCheck();

      expect(await removed).toBe(clientId);
    } finally {
      await connection.stop();
    }
  });

  test('arr instance health changes and removal broadcast to the health hub', async ({ api, mocks }) => {
    await mocks.arr.stub(ArrStubs.arrHealthStub());

    const connection = buildHubConnection({
      accessToken: adminTokens().accessToken,
      hubUrl: HUB_URL,
    });
    await connection.start();

    const name = `health-hub-arr-${Date.now()}`;
    let instanceId = '';
    try {
      const downPromise = waitForEvent<Record<string, unknown>>(
        connection,
        'ArrHealthStatusChanged',
        (payload) => payload.instanceName === name && payload.isHealthy === false,
      );
      downPromise.catch(() => undefined);
      const created = await (
        await api.arr.createInstance('radarr', {
          name,
          url: 'http://localhost:1',
          apiKey: 'health-hub-arr-key',
          version: 3,
          enabled: true,
        })
      ).json();
      instanceId = created.id as string;
      await api.health.checkAll();
      const down = await downPromise;
      expectKeys(down, [
        'instanceId', 'instanceName', 'instanceType', 'isHealthy', 'lastChecked', 'errorMessage',
      ]);
      expect(down).toMatchObject({ instanceId, instanceName: name, isHealthy: false });
      expect(String(down.errorMessage)).toBeTruthy();

      const upPromise = waitForEvent<Record<string, unknown>>(
        connection,
        'ArrHealthStatusChanged',
        (payload) => payload.instanceId === instanceId && payload.isHealthy === true,
      );
      const updated = await api.arr.updateInstance('radarr', instanceId, {
        name,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: 'health-hub-arr-key',
        version: 3,
        enabled: true,
      });
      expect(updated.ok).toBe(true);
      await api.health.checkAll();
      const up = await upPromise;
      expect(up).toMatchObject({ instanceId, instanceName: name, isHealthy: true });

      const removedId = instanceId;
      const removedPromise = waitForEvent<string>(
        connection,
        'ArrInstanceRemoved',
        (id) => id === removedId,
      );
      const deleted = await api.arr.deleteInstance('radarr', instanceId);
      expect(deleted.status).toBe(204);
      instanceId = '';
      await api.health.checkAll();
      expect(await removedPromise).toBe(removedId);
    } finally {
      if (instanceId) {
        await api.arr.deleteInstance('radarr', instanceId);
      }
      await connection.stop();
    }
  });

  test('connection without token is rejected', async () => {
    const connection = buildHubConnection({
      accessToken: '',
      hubUrl: HUB_URL,
    });
    await expect(connection.start()).rejects.toThrow();
  });
});
