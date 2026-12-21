import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { loginAndGotoSettings } from '../helpers/ui';
import { restartAppAndWait } from '../helpers/test-lifecycle';

const ENV_API_KEY = 'a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90';

const probe = (key: string) =>
  fetch(`${TEST_CONFIG.appUrl}/api/configuration/general`, { headers: { 'X-API-Key': key } });

// Playwright runs every setup project before any folder, so a setup cannot scope the variable to this folder.
test.beforeAll(async () => {
  await restartAppAndWait({ env: { E2E_APP_API_KEY: ENV_API_KEY } });
});

// The folders after this one run on the state the leg's first setup left, which configures OIDC.
test.afterAll(async () => {
  await restartAppAndWait({ env: { E2E_APP_API_KEY: '' }, configureOidc: true });
});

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

  test('settings page disables regenerate and names the variable in a tooltip', async ({ page }) => {
    await loginAndGotoSettings(page, 'account');
    const card = page.locator('app-card').filter({ hasText: 'API Key' });

    const regenerate = card.getByRole('button', { name: 'Regenerate API Key' });
    await expect(regenerate).toBeDisabled();

    await card.locator('app-tooltip').hover();
    await expect(card.getByText(/CLEANUPARR_API_KEY/)).toBeVisible();
  });
});
