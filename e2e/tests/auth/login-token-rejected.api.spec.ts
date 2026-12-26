import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';
import { generateTotpCode } from '../helpers/totp';

test.describe('Auth: login token is not a bearer token', () => {
  test('a pending 2FA login token gets 401 while an access token gets 200', async ({ api, anonymousApi }) => {
    const enable = await api.account.enable2fa(TEST_CONFIG.adminPassword);
    expect(enable.ok).toBe(true);
    const setup: { secret: string } = await enable.json();
    const verify = await api.account.enable2faVerify(generateTotpCode(setup.secret));
    expect(verify.ok).toBe(true);

    try {
      const login = await anonymousApi.auth.login(TEST_CONFIG.adminUsername, TEST_CONFIG.adminPassword);
      expect(login.status).toBe(200);
      const loginBody = await login.json();
      expect(loginBody.requiresTwoFactor).toBe(true);
      expect(loginBody.loginToken).toEqual(expect.any(String));

      const withLoginToken = new CleanuparrApi({ token: loginBody.loginToken });
      const rejected = await withLoginToken.general.getConfig();
      expect(rejected.status).toBe(401);

      const twoFactor = await anonymousApi.auth.loginTwoFactor(
        loginBody.loginToken,
        generateTotpCode(setup.secret),
      );
      expect(twoFactor.status).toBe(200);
      const tokens: { accessToken: string } = await twoFactor.json();

      const withAccessToken = new CleanuparrApi({ token: tokens.accessToken });
      const allowed = await withAccessToken.general.getConfig();
      expect(allowed.status).toBe(200);
    } finally {
      const account = await (await api.account.get()).json();
      if (account.twoFactorEnabled) {
        const disable = await api.account.disable2fa(
          TEST_CONFIG.adminPassword,
          generateTotpCode(setup.secret),
        );
        expect(disable.status).toBe(200);
      }
    }
  });
});
