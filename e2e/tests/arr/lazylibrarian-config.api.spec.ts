import { test, expect, TEST_CONFIG } from '../fixtures/base';

const MASK = '••••••••';

interface InstanceBody {
  id: string;
  name: string;
  url: string;
  apiKey: string;
  enabled: boolean;
  version: number;
}

interface ConfigBody {
  id: string;
  type: string;
  failedImportMaxStrikes: number;
  instances: InstanceBody[];
}

test.describe('Arr: LazyLibrarian config', () => {
  test('GET returns the config and PUT persists the base setting', async ({ api }) => {
    const beforeRes = await api.arr.getConfig('lazylibrarian');
    expect(beforeRes.status).toBe(200);
    const before: ConfigBody = await beforeRes.json();
    expect(before.type).toBe('LazyLibrarian');
    expect(Array.isArray(before.instances)).toBe(true);

    const nextStrikes = before.failedImportMaxStrikes === 6 ? 7 : 6;
    try {
      const update = await api.arr.updateConfig('lazylibrarian', { failedImportMaxStrikes: nextStrikes });
      expect(update.status).toBe(200);

      const after: ConfigBody = await (await api.arr.getConfig('lazylibrarian')).json();
      expect(after.failedImportMaxStrikes).toBe(nextStrikes);
    } finally {
      const restore = await api.arr.updateConfig('lazylibrarian', {
        failedImportMaxStrikes: before.failedImportMaxStrikes,
      });
      expect(restore.status).toBe(200);
    }
  });

  test('an instance api key comes back masked and saving the mask keeps the real key', async ({
    api,
    mocks,
  }) => {
    const realKey = 'e2e-lazylibrarian-real-key-123456';
    const name = `lazylibrarian-mask-${Date.now()}`;

    await mocks.arr.stub({
      request: {
        method: 'GET',
        urlPath: '/api',
        queryParameters: {
          apikey: { equalTo: realKey },
          cmd: { equalTo: 'getVersion' },
        },
      },
      response: { status: 200, jsonBody: { Success: true } },
    });

    const create = await api.arr.createInstance('lazylibrarian', {
      name,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: realKey,
      version: 1,
      enabled: true,
    });
    expect(create.status).toBeLessThan(300);
    const created: InstanceBody = await create.json();
    expect(created.id).toBeTruthy();
    expect(created.apiKey).toBe(MASK);
    expect(created.apiKey).not.toBe(realKey);

    try {
      const config: ConfigBody = await (await api.arr.getConfig('lazylibrarian')).json();
      const listed = config.instances.find((instance) => instance.id === created.id);
      expect(listed, 'created instance should be listed').toBeDefined();
      expect(listed?.apiKey).toBe(MASK);

      const update = await api.arr.updateInstance('lazylibrarian', created.id, {
        name: `${name}-renamed`,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: MASK,
        version: 1,
        enabled: true,
      });
      expect(update.status).toBe(200);
      const updated: InstanceBody = await update.json();
      expect(updated.name).toBe(`${name}-renamed`);
      expect(updated.apiKey).toBe(MASK);

      const testRes = await api.client.post('/api/configuration/lazylibrarian/instances/test', {
        name: `${name}-renamed`,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: MASK,
        version: 1,
        instanceId: created.id,
      });
      const testText = await testRes.text();
      expect(testRes.status, testText).toBe(200);

      const requests = await mocks.arr.findRequests({ method: 'GET', urlPath: '/api' });
      expect(requests.length).toBeGreaterThan(0);
      const lastUrl = new URL(requests[requests.length - 1].absoluteUrl);
      expect(lastUrl.searchParams.get('apikey')).toBe(realKey);
      expect(lastUrl.searchParams.get('cmd')).toBe('getVersion');

      const afterConfig: ConfigBody = await (await api.arr.getConfig('lazylibrarian')).json();
      const afterListed = afterConfig.instances.find((instance) => instance.id === created.id);
      expect(afterListed?.name).toBe(`${name}-renamed`);
      expect(afterListed?.apiKey).toBe(MASK);
    } finally {
      const deleted = await api.arr.deleteInstance('lazylibrarian', created.id);
      expect(deleted.status).toBe(204);
    }
  });
});
