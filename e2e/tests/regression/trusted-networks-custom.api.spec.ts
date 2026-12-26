import type { APIRequestContext } from '@playwright/test';
import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';

const PROXY = TEST_CONFIG.proxyUrl;

async function adminApi(): Promise<CleanuparrApi> {
  const api = new CleanuparrApi();
  const tokens = await api.auth.loginAndCaptureTokens(
    TEST_CONFIG.adminUsername,
    TEST_CONFIG.adminPassword,
  );
  api.setToken(tokens.accessToken);
  return api;
}

async function forwardedAuth(
  request: APIRequestContext,
  forwardedFor: string,
): Promise<{ authBypassActive: boolean; configStatus: number }> {
  const headers = { 'X-Forwarded-For': forwardedFor };
  const status = await request.get(`${PROXY}/xff-client/api/auth/status`, { headers });
  expect(status.status()).toBe(200);
  const body = await status.json();

  const config = await request.get(`${PROXY}/xff-client/api/configuration/general`, { headers });

  return { authBypassActive: body.authBypassActive, configStatus: config.status() };
}

test.describe.serial('Custom trusted networks', () => {
  test.beforeAll(async () => {
    const api = await adminApi();
    await api.general.setAuthBypass({
      disableAuthForLocalAddresses: true,
      trustForwardedHeaders: true,
      trustedNetworks: ['203.0.113.0/24', '2001:db8:1234::/64'],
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

  test('IPv4 CIDR trusts an address inside and rejects one outside', async ({ request }) => {
    expect(await forwardedAuth(request, '203.0.113.40')).toEqual({
      authBypassActive: true,
      configStatus: 200,
    });
    expect(await forwardedAuth(request, '198.51.100.40')).toEqual({
      authBypassActive: false,
      configStatus: 401,
    });
  });

  test('IPv6 CIDR trusts an address inside and rejects one outside', async ({ request }) => {
    expect(await forwardedAuth(request, '2001:db8:1234::5')).toEqual({
      authBypassActive: true,
      configStatus: 200,
    });
    expect(await forwardedAuth(request, '2001:db8:1235::5')).toEqual({
      authBypassActive: false,
      configStatus: 401,
    });
  });

  test('an invalid trusted network entry returns 400 and changes nothing', async ({ api, request }) => {
    const before = await api.general.getJsonConfig();
    const auth = before.auth as Record<string, unknown>;
    const valid = auth.trustedNetworks as string[];

    for (const bad of ['not-an-ip', '203.0.113.0/33', '2001:db8:1234::/129']) {
      const res = await api.general.updateConfig({
        ...before,
        auth: { ...auth, trustedNetworks: [...valid, bad] },
      });
      expect(res.status).toBe(400);
      expect((await res.json()).detail).toContain('Invalid IP address or CIDR range');
      expect(await api.general.getJsonConfig()).toEqual(before);
    }

    expect(await forwardedAuth(request, '203.0.113.40')).toEqual({
      authBypassActive: true,
      configStatus: 200,
    });
  });
});
