import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';
import { adminLogin, ensureAdminAccount } from '../helpers/api';
import { recreateAppWithEnv, restartAppAndWait } from '../helpers/test-lifecycle';

const BASE_PATH = '/cleanuparr';
const APP_URL = TEST_CONFIG.appUrl;
const PREFIXED_URL = `${APP_URL}${BASE_PATH}`;

async function waitForPrefixedApp(timeoutMs = 90_000): Promise<void> {
  const start = Date.now();
  while (Date.now() - start < timeoutMs) {
    try {
      const res = await fetch(`${PREFIXED_URL}/health`);
      if (res.ok) {
        return;
      }
    } catch {
      // not ready yet
    }
    await new Promise((resolve) => setTimeout(resolve, 1_000));
  }
  throw new Error(`App under ${BASE_PATH} did not become ready within ${timeoutMs}ms`);
}

test.describe.serial('General: BASE_PATH deployment', () => {
  let adminToken: string;

  test.beforeAll(async () => {
    recreateAppWithEnv({ E2E_BASE_PATH: BASE_PATH });
    await waitForPrefixedApp();

    const api = new CleanuparrApi({ baseUrl: PREFIXED_URL });
    await ensureAdminAccount(api);
    await adminLogin(api);
    adminToken = api.client.token ?? '';
  });

  test.afterAll(async () => {
    await restartAppAndWait({ env: { E2E_BASE_PATH: '' }, configureOidc: true });
  });

  test('root redirects to the base path', async () => {
    const res = await fetch(`${APP_URL}/`, { redirect: 'manual' });
    expect(res.status).toBe(302);
    expect(res.headers.get('location')).toBe(`${BASE_PATH}/`);
  });

  test('API routes are served under the prefix', async () => {
    const status = await fetch(`${PREFIXED_URL}/api/auth/status`);
    expect(status.status).toBe(200);
    expect((await status.json()).setupCompleted).toBe(true);

    const general = await fetch(`${PREFIXED_URL}/api/configuration/general`, {
      headers: { Authorization: `Bearer ${adminToken}` },
    });
    expect(general.status).toBe(200);
  });

  test('paths outside the prefix return 404', async () => {
    const api = await fetch(`${APP_URL}/api/auth/status`);
    expect(api.status).toBe(404);

    const page = await fetch(`${APP_URL}/dashboard`);
    expect(page.status).toBe(404);
  });

  test('manifest reports the prefixed start URL', async () => {
    const res = await fetch(`${PREFIXED_URL}/manifest.webmanifest`);
    expect(res.status).toBe(200);
    expect(res.headers.get('content-type')).toContain('application/manifest+json');
    const manifest = await res.json();
    expect(manifest.start_url).toBe(BASE_PATH);
    expect(manifest.theme_color).toBe('#121213');
    expect(manifest.background_color).toBe('#121213');
    expect(Array.isArray(manifest.icons)).toBe(true);
  });

  test('SPA paths serve index.html with the base path injected', async () => {
    for (const path of ['/', '/dashboard', '/auth/login']) {
      const res = await fetch(`${PREFIXED_URL}${path}`);
      expect(res.status, path).toBe(200);
      expect(res.headers.get('content-type'), path).toContain('text/html');
      const html = await res.text();
      expect(html, path).toContain(`window['_server_base_path'] = '${BASE_PATH}';`);
    }
  });
});
