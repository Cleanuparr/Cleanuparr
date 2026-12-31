import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { runCleanup } from '../helpers/download-cleaner';

test.describe('HTTP max retries', () => {
  test('sends retries plus one request for two different values', async ({ api, mocks }, testInfo) => {
    test.setTimeout(60_000);
    const original = await api.general.getJsonConfig();

    try {
      await mocks.arr.stub({
        priority: 1,
        request: { method: 'GET', urlPathPattern: '/api/v[0-9]+/system/status' },
        response: { status: 500, body: 'server error' },
      });

      for (const retries of [1, 2]) {
        await api.general.patch({ httpMaxRetries: retries });
        await mocks.arr.resetRequests();

        const res = await api.arr.testInstance('sonarr', {
          name: `retry-${retries}`,
          url: TEST_CONFIG.mocks.arrUrl,
          apiKey: 'retry-key',
          version: 3,
        });
        expect(res.status, `test connection with httpMaxRetries=${retries}`).toBe(400);

        const attempts = await mocks.arr.findRequests({
          method: 'GET',
          urlPattern: '/api/v[0-9]+/system/status.*',
        });
        expect(attempts.length, `attempts with httpMaxRetries=${retries}`).toBe(retries + 1);
      }
    } finally {
      await runCleanup(testInfo, [() => api.general.patch(original)]);
    }
  });
});
