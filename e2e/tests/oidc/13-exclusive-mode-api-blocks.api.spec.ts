import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';
import { currentPasswordHeaders } from '../helpers/current-password';

let adminToken: string;

function adminApi(): CleanuparrApi {
  return new CleanuparrApi({ token: adminToken });
}

test.describe.serial('OIDC: exclusive mode blocks credential and Plex APIs', () => {
  test.beforeAll(async () => {
    const bootstrap = new CleanuparrApi();
    const tokens = await bootstrap.auth.loginAndCaptureTokens(
      TEST_CONFIG.adminUsername,
      TEST_CONFIG.adminPassword,
    );
    adminToken = tokens.accessToken;
    await adminApi().account.patchOidcConfig({ exclusiveMode: true });
  });

  test.afterAll(async () => {
    try {
      await adminApi().account.patchOidcConfig({ exclusiveMode: false });
    } catch {
      // best-effort cleanup
    }
  });

  test('password change is refused', async () => {
    const res = await adminApi().account.changePassword(
      TEST_CONFIG.adminPassword,
      'NewE2ePass123!@#',
    );
    expect(res.status).toBe(403);
    expect((await res.json()).detail).toContain('OIDC exclusive mode');
  });

  test('login/2fa is refused', async ({ anonymousApi }) => {
    const res = await anonymousApi.auth.loginTwoFactor('not-a-login-token', '000000');
    expect(res.status).toBe(403);
    expect((await res.json()).detail).toBe('Login with credentials is disabled. Use OIDC to sign in.');
  });

  test('Plex link, link verify and unlink are refused', async () => {
    const link = await adminApi().client.request('/api/account/plex/link', {
      method: 'POST',
      headers: currentPasswordHeaders(),
    });
    expect(link.status).toBe(403);
    expect((await link.json()).detail).toContain('OIDC exclusive mode');

    const verify = await adminApi().client.request('/api/account/plex/link/verify', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', ...currentPasswordHeaders() },
      body: JSON.stringify({ pinId: 1 }),
    });
    expect(verify.status).toBe(403);
    expect((await verify.json()).detail).toContain('OIDC exclusive mode');

    const unlink = await adminApi().client.delete('/api/account/plex/link');
    expect(unlink.status).toBe(403);
    expect((await unlink.json()).detail).toContain('OIDC exclusive mode');
  });
});
