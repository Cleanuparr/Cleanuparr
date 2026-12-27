import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';

const APP = TEST_CONFIG.appUrl;
const OTHER_SITE = 'https://other-site.example';

async function adminApi(): Promise<CleanuparrApi> {
  const api = new CleanuparrApi();
  const tokens = await api.auth.loginAndCaptureTokens(
    TEST_CONFIG.adminUsername,
    TEST_CONFIG.adminPassword,
  );
  api.setToken(tokens.accessToken);
  return api;
}

test.describe.serial('Local login bypass and other sites', () => {
  test.beforeAll(async () => {
    const api = await adminApi();
    await api.general.setAuthBypass({
      disableAuthForLocalAddresses: true,
      trustForwardedHeaders: false,
      trustedNetworks: [],
    });
  });

  test.afterAll(async () => {
    const api = await adminApi();
    await api.general.setAuthBypass({
      disableAuthForLocalAddresses: false,
      trustForwardedHeaders: false,
      trustedNetworks: [],
    });
  });

  for (const path of ['/api/health/check-all', '/api/hubs/app/negotiate?negotiateVersion=1']) {
    test(`POST ${path} needs a login when another site sends it`, async ({ request }) => {
      const own = await request.post(`${APP}${path}`, { headers: { Origin: new URL(APP).origin } });
      expect(own.status()).toBe(200);

      const other = await request.post(`${APP}${path}`, { headers: { Origin: OTHER_SITE } });
      expect(other.status()).toBe(401);
    });
  }

  test('the status shows no bypass to another site', async ({ request }) => {
    const own = await request.get(`${APP}/api/auth/status`);
    expect((await own.json()).authBypassActive).toBe(true);

    const other = await request.get(`${APP}/api/auth/status`, { headers: { Origin: OTHER_SITE } });
    expect((await other.json()).authBypassActive).toBe(false);
  });

  test('the UI opens without a login', async ({ page }) => {
    await page.goto(`${APP}/dashboard`);
    await expect(page.getByRole('heading', { name: 'Dashboard', level: 1 })).toBeVisible();
  });
});
