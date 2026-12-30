import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { TokenResponse } from '../helpers/api/auth';

test.describe('Auth: logout with a replaced refresh token', () => {
  test('revokes the replacement refresh token', async ({ anonymousApi }) => {
    const tokens = await anonymousApi.auth.loginAndCaptureTokens(
      TEST_CONFIG.adminUsername,
      TEST_CONFIG.adminPassword,
    );

    const rotate = await anonymousApi.auth.refresh(tokens.refreshToken);
    expect(rotate.status).toBe(200);
    const replacement: TokenResponse = await rotate.json();

    const logout = await anonymousApi.auth.logout(tokens.refreshToken);
    expect(logout.status).toBe(200);
    expect((await logout.json()).message).toBe('Logged out');

    const refresh = await anonymousApi.auth.refresh(replacement.refreshToken);
    expect(refresh.status).toBe(401);
  });

  test('another session stays signed in', async ({ anonymousApi }) => {
    const firstTokens = await anonymousApi.auth.loginAndCaptureTokens(
      TEST_CONFIG.adminUsername,
      TEST_CONFIG.adminPassword,
    );
    const otherTokens = await anonymousApi.auth.loginAndCaptureTokens(
      TEST_CONFIG.adminUsername,
      TEST_CONFIG.adminPassword,
    );

    const rotate = await anonymousApi.auth.refresh(firstTokens.refreshToken);
    expect(rotate.status).toBe(200);
    const replacement: TokenResponse = await rotate.json();

    const logout = await anonymousApi.auth.logout(firstTokens.refreshToken);
    expect(logout.status).toBe(200);

    const replacementRefresh = await anonymousApi.auth.refresh(replacement.refreshToken);
    expect(replacementRefresh.status).toBe(401);

    const otherRefresh = await anonymousApi.auth.refresh(otherTokens.refreshToken);
    expect(otherRefresh.status).toBe(200);
  });
});
