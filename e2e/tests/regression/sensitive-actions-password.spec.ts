import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';
import { currentPasswordHeaders } from '../helpers/current-password';

const APP = TEST_CONFIG.appUrl;

async function adminApi(): Promise<CleanuparrApi> {
  const api = new CleanuparrApi();
  const tokens = await api.auth.loginAndCaptureTokens(
    TEST_CONFIG.adminUsername,
    TEST_CONFIG.adminPassword,
  );
  api.setToken(tokens.accessToken);
  return api;
}

test.describe.serial('Sensitive actions and the current password', () => {
  test.beforeAll(async () => {
    const api = await adminApi();
    await api.general.setAuthBypass({
      disableAuthForLocalAddresses: true,
      trustForwardedHeaders: false,
      trustedNetworks: [],
    });
  });

  test.afterAll(async () => {
    // The wrong password test leaves the account briefly locked out.
    await new Promise((resolve) => setTimeout(resolve, 3000));
    const api = await adminApi();
    await api.general.setAuthBypass({
      disableAuthForLocalAddresses: false,
      trustForwardedHeaders: false,
      trustedNetworks: [],
    });
  });

  test('sensitive actions without the password return password_required', async ({ request }) => {
    const key = await request.get(`${APP}/api/account/api-key`);
    expect(key.status()).toBe(403);
    expect((await key.json()).code).toBe('password_required');

    const verify = await request.post(`${APP}/api/account/plex/link/verify`, {
      data: { pinId: 1 },
    });
    expect(verify.status()).toBe(403);
    expect((await verify.json()).code).toBe('password_required');
  });

  test('the right password allows the action for every identity', async ({ request }) => {
    const right = await request.get(`${APP}/api/account/api-key`, {
      headers: currentPasswordHeaders(),
    });
    expect(right.status()).toBe(200);
    expect(typeof (await right.json()).apiKey).toBe('string');

    const api = await adminApi();
    const jwtWithoutPassword = await request.get(`${APP}/api/account/api-key`, {
      headers: { Authorization: `Bearer ${api.client.token}` },
    });
    expect(jwtWithoutPassword.status()).toBe(403);
    expect((await jwtWithoutPassword.json()).code).toBe('password_required');

    const jwt = await request.get(`${APP}/api/account/api-key`, {
      headers: {
        Authorization: `Bearer ${api.client.token}`,
        ...currentPasswordHeaders(),
      },
    });
    expect(jwt.status()).toBe(200);

    const apiKey = (await (await api.account.getApiKey()).json()).apiKey as string;
    const keyedWithoutPassword = await request.get(`${APP}/api/account/api-key`, {
      headers: { 'X-Api-Key': apiKey },
    });
    expect(keyedWithoutPassword.status()).toBe(403);
    expect((await keyedWithoutPassword.json()).code).toBe('password_required');

    const keyed = await request.get(`${APP}/api/account/api-key`, {
      headers: { 'X-Api-Key': apiKey, ...currentPasswordHeaders() },
    });
    expect(keyed.status()).toBe(200);
  });

  test('the UI asks for the password and reveals the API key', async ({ page }) => {
    await page.goto(`${APP}/settings/account`);
    const card = page.locator('app-card').filter({ hasText: 'API Key' });
    await expect(card.getByRole('button', { name: 'Reveal' })).toBeVisible();

    await card.getByRole('button', { name: 'Reveal' }).click();
    const dialog = page.getByRole('dialog', { name: 'Password Required' });
    await expect(dialog).toBeVisible();
    await dialog.getByLabel('Password').fill(TEST_CONFIG.adminPassword);
    await dialog.getByRole('button', { name: 'Continue' }).click();

    await expect(dialog).toBeHidden();
    await expect(card.getByRole('button', { name: 'Hide' })).toBeVisible();
    await expect(card.locator('.api-key-value--masked')).toHaveCount(0);
  });

  test('changing auth settings needs the password and nothing is saved without it', async ({
    request,
  }) => {
    const configRes = await request.get(`${APP}/api/configuration/general`);
    expect(configRes.status()).toBe(200);
    const config = await configRes.json();
    const before = config.auth;

    const authChange = await request.put(`${APP}/api/configuration/general`, {
      data: {
        ...config,
        auth: { ...config.auth, trustedNetworks: ['10.0.0.0/8'] },
      },
    });
    expect(authChange.status()).toBe(403);
    expect((await authChange.json()).code).toBe('password_required');

    const afterRes = await request.get(`${APP}/api/configuration/general`);
    const after = await afterRes.json();
    expect(after.auth).toEqual(before);

    const unrelated = await request.put(`${APP}/api/configuration/general`, {
      data: { ...config, displaySupportBanner: !config.displaySupportBanner },
    });
    expect(unrelated.status()).toBe(200);

    const restored = await request.put(`${APP}/api/configuration/general`, {
      data: { ...config, displaySupportBanner: config.displaySupportBanner },
    });
    expect(restored.status()).toBe(200);
  });

  test('a wrong password is refused and repeated attempts are locked out', async ({ request }) => {
    const wrong = await request.get(`${APP}/api/account/api-key`, {
      headers: { 'X-Current-Password': 'wrong-password' },
    });
    expect(wrong.status()).toBe(403);
    const body = await wrong.json();
    expect(body.code).toBe('password_required');
    expect(body.detail).toBe('Invalid password');

    const locked = await request.get(`${APP}/api/account/api-key`, {
      headers: currentPasswordHeaders(),
    });
    expect(locked.status()).toBe(429);
    expect((await locked.json()).detail).toBe('Account is locked');
  });
});
