import { test, expect, CleanuparrApi, TEST_CONFIG } from '../fixtures/base';

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

/** Waits past a lockout window so the test starts from a clean failed-attempt count. */
async function loginWhenUnlocked(api: CleanuparrApi, username: string, password: string): Promise<Response> {
  const deadline = Date.now() + 15_000;
  for (;;) {
    const res = await api.auth.login(username, password);
    if (res.status !== 429) {
      return res;
    }
    if (Date.now() > deadline) {
      return res;
    }
    const body = await res.clone().json().catch(() => ({}) as { retryAfterSeconds?: number });
    await sleep((body.retryAfterSeconds ?? 2) * 1000 + 300);
  }
}

test.describe('Auth: login, refresh and logout', () => {
  test('admin login returns access and refresh tokens', async ({ api }) => {
    const res = await api.auth.login(TEST_CONFIG.adminUsername, TEST_CONFIG.adminPassword);
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(body.requiresTwoFactor).toBe(false);
    expect(body.tokens.accessToken).toBeTruthy();
    expect(body.tokens.refreshToken).toBeTruthy();
    expect(body.tokens.expiresIn).toBeGreaterThan(0);
  });

  test('login rejects wrong password and unknown user', async ({ anonymousApi }) => {
    const unlocked = await loginWhenUnlocked(
      anonymousApi,
      TEST_CONFIG.adminUsername,
      TEST_CONFIG.adminPassword,
    );
    expect(unlocked.status).toBe(200);

    const wrong = await anonymousApi.auth.login(TEST_CONFIG.adminUsername, 'wrong-password');
    expect(wrong.status).toBe(401);
    const wrongBody = await wrong.json();
    expect(wrongBody.detail).toBe('Invalid credentials');
    expect(wrongBody.retryAfterSeconds).toBe(2);

    const locked = await anonymousApi.auth.login(
      TEST_CONFIG.adminUsername,
      TEST_CONFIG.adminPassword,
    );
    expect(locked.status).toBe(429);
    const lockedBody = await locked.json();
    await sleep((lockedBody.retryAfterSeconds ?? 2) * 1000 + 300);

    const reset = await loginWhenUnlocked(
      anonymousApi,
      TEST_CONFIG.adminUsername,
      TEST_CONFIG.adminPassword,
    );
    expect(reset.status).toBe(200);

    const unknown = await anonymousApi.auth.login('does-not-exist', 'whatever');
    expect(unknown.status).toBe(401);
    const unknownBody = await unknown.json();
    expect(unknownBody.detail).toBe('Invalid credentials');
    expect(unknownBody.retryAfterSeconds).toBe(2);

    await sleep((unknownBody.retryAfterSeconds ?? 2) * 1000 + 300);
    const finalReset = await anonymousApi.auth.login(
      TEST_CONFIG.adminUsername,
      TEST_CONFIG.adminPassword,
    );
    expect(finalReset.status).toBe(200);
  });

  test('login accepts the username in another letter case', async ({ anonymousApi }) => {
    const res = await loginWhenUnlocked(
      anonymousApi,
      TEST_CONFIG.adminUsername.toUpperCase(),
      TEST_CONFIG.adminPassword,
    );
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(body.requiresTwoFactor).toBe(false);
    expect(body.tokens.accessToken).toBeTruthy();
    expect(body.tokens.refreshToken).toBeTruthy();
  });

  test('refresh rotates the refresh token', async ({ anonymousApi }) => {
    const login = await loginWhenUnlocked(
      anonymousApi,
      TEST_CONFIG.adminUsername,
      TEST_CONFIG.adminPassword,
    );
    expect(login.status).toBe(200);
    const first = (await login.json()).tokens as {
      accessToken: string;
      refreshToken: string;
      expiresIn: number;
    };

    const refreshed = await anonymousApi.auth.refresh(first.refreshToken);
    expect(refreshed.status).toBe(200);
    const body = await refreshed.json();
    expect(body.accessToken).toBeTruthy();
    expect(body.refreshToken).toBeTruthy();
    expect(body.refreshToken).not.toBe(first.refreshToken);

    const reused = await anonymousApi.auth.refresh(first.refreshToken);
    expect(reused.status).toBe(401);

    const next = await anonymousApi.auth.refresh(body.refreshToken);
    expect(next.status).toBe(200);
    const nextBody = await next.json();
    expect(nextBody.accessToken).toBeTruthy();

    const account = await fetch(`${TEST_CONFIG.appUrl}/api/account`, {
      headers: { Authorization: `Bearer ${nextBody.accessToken}` },
    });
    expect(account.status).toBe(200);
  });

  test('refresh with revoked token returns 401', async ({ anonymousApi }) => {
    const tokens = await anonymousApi.auth.loginAndCaptureTokens(
      TEST_CONFIG.adminUsername,
      TEST_CONFIG.adminPassword,
    );
    const logout = await anonymousApi.auth.logout(tokens.refreshToken);
    expect(logout.ok).toBe(true);
    const res = await anonymousApi.auth.refresh(tokens.refreshToken);
    expect(res.status).toBe(401);
  });

  test('protected endpoint requires bearer token', async ({ anonymousApi }) => {
    const res = await anonymousApi.general.getConfig();
    expect(res.status).toBe(401);
  });

  test('protected endpoint accepts valid bearer token', async ({ api }) => {
    const res = await api.general.getConfig();
    expect(res.status).toBe(200);
  });

  test('auth status returns setup-completed state', async ({ anonymousApi }) => {
    const res = await anonymousApi.auth.status();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(body.setupCompleted).toBe(true);
  });
});
