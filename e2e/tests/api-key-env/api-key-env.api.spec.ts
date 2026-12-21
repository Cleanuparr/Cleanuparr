import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { ENV_API_KEY } from './env-api-key';

const probe = (key: string) =>
  fetch(`${TEST_CONFIG.appUrl}/api/configuration/general`, { headers: { 'X-API-Key': key } });

test.describe('Account: API key from environment', () => {
  test('the environment key authenticates right after setup', async () => {
    expect((await probe(ENV_API_KEY)).status).toBe(200);
  });

  test('GET returns the environment key', async ({ api }) => {
    const res = await api.account.getApiKey();
    expect(res.status).toBe(200);
    expect((await res.json()).apiKey).toBe(ENV_API_KEY);
  });

  test('GET account reports the key as environment-managed', async ({ api }) => {
    const res = await api.account.get();
    expect(res.status).toBe(200);
    expect((await res.json()).apiKeyFromEnvironment).toBe(true);
  });

  test('regenerate is rejected and the key keeps working', async ({ api }) => {
    const res = await api.account.regenerateApiKey();
    expect(res.status).toBe(409);
    expect(await res.text()).toContain('CLEANUPARR_API_KEY');
    expect((await probe(ENV_API_KEY)).status).toBe(200);
  });
});
