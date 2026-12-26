import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { ArrStubs } from '../helpers/mocks';

test.describe('Arr instances: disabled instances are not processed', () => {
  test('an enabled instance receives the queue read while a disabled one receives nothing', async ({ api, mocks }) => {
    await ArrStubs.applyArrDefaults(mocks.arr);

    const enabledCreate = await api.arr.createInstance('sonarr', {
      name: `enabled-arr-${Date.now()}`,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'enabled-key',
      version: 3,
      enabled: true,
    });
    expect(enabledCreate.status).toBeLessThan(300);
    const enabledInstance: { id: string } = await enabledCreate.json();

    const disabledCreate = await api.arr.createInstance('radarr', {
      name: `disabled-arr-${Date.now()}`,
      url: TEST_CONFIG.mocks.blocklistUrl,
      apiKey: 'disabled-key',
      version: 3,
      enabled: false,
    });
    expect(disabledCreate.status).toBeLessThan(300);
    const disabledInstance: { id: string } = await disabledCreate.json();

    try {
      const token = await loginAndGetToken();
      await runJob(token, 'QueueCleaner');

      const queueReads = await mocks.arr.findRequests({ method: 'GET', urlPath: '/api/v3/queue' });
      expect(queueReads.length, 'the enabled instance must receive the queue read').toBeGreaterThan(0);

      const requests = await mocks.blocklist.requests();
      expect(requests, 'the disabled instance must receive no request').toHaveLength(0);
    } finally {
      await api.arr.deleteInstance('sonarr', enabledInstance.id);
      await api.arr.deleteInstance('radarr', disabledInstance.id);
    }
  });
});
