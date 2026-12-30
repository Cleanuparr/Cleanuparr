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
});
