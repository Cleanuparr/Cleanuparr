import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';
import { restartComposeService, restartAppAndWait } from '../helpers/test-lifecycle';
import { waitForApp } from '../helpers/app-api';
import { generateTotpCode } from '../helpers/totp';

interface SetupAccountResponse {
  userId: string;
  setupToken: string;
}

interface TotpSetup {
  secret: string;
  qrCodeUri: string;
  recoveryCodes: string[];
}

interface LoginBody {
  requiresTwoFactor: boolean;
  loginToken?: string;
  tokens: { accessToken: string; refreshToken: string; expiresIn: number } | null;
}

test.describe.serial('Auth: first-run setup', () => {
  const api = new CleanuparrApi();

  test.beforeAll(async () => {
    restartComposeService('app');
    await waitForApp();
    await expect
      .poll(async () => (await api.auth.status()).status, { timeout: 30_000 })
      .toBe(200);
  });

  test.afterAll(async () => {
    await restartAppAndWait({ configureOidc: true });
  });

  test('setup creates the admin, enables 2FA, completes, then login needs TOTP and setup endpoints are refused', async () => {
    const statusBefore = await api.auth.status();
    expect(statusBefore.status).toBe(200);
    expect((await statusBefore.json()).setupCompleted).toBe(false);

    const generateBeforeAccount = await api.client.post('/api/auth/setup/2fa/generate');
    expect(generateBeforeAccount.status).toBe(400);
    expect((await generateBeforeAccount.json()).detail).toBe('Create an account first');

    const verifyBeforeAccount = await api.client.post('/api/auth/setup/2fa/verify', { code: '123456' });
    expect(verifyBeforeAccount.status).toBe(400);
    expect((await verifyBeforeAccount.json()).detail).toBe('Create an account first');

    const completeBeforeAccount = await api.auth.setupComplete();
    expect(completeBeforeAccount.status).toBe(400);
    expect((await completeBeforeAccount.json()).detail).toBe('Create an account first');

    const created = await api.auth.setupAccount(TEST_CONFIG.adminUsername, TEST_CONFIG.adminPassword);
    expect(created.status).toBe(201);
    const createdBody: SetupAccountResponse = await created.json();
    expect(createdBody.userId).toEqual(expect.any(String));
    expect(createdBody.setupToken).toEqual(expect.any(String));

    const duplicate = await api.auth.setupAccount('second-admin', 'SecondPassword123!');
    expect(duplicate.status).toBe(409);
    expect((await duplicate.json()).detail).toContain('Account already exists');

    const locked = await api.auth.setupAccount(TEST_CONFIG.adminUsername, TEST_CONFIG.adminPassword);
    expect(locked.status).toBe(429);

    let renewed = locked;
    await expect
      .poll(async () => {
        renewed = await api.auth.setupAccount(TEST_CONFIG.adminUsername, TEST_CONFIG.adminPassword);
        return renewed.status;
      })
      .toBe(200);
    const renewedBody: SetupAccountResponse = await renewed.json();
    expect(renewedBody.userId).toBe(createdBody.userId);

    const generate = await api.auth.setupGenerateTwoFactor(renewedBody.setupToken);
    expect(generate.status).toBe(200);
    const setup: TotpSetup = await generate.json();
    expect(setup.secret).toEqual(expect.any(String));
    expect(setup.qrCodeUri).toContain('otpauth://');
    expect(setup.recoveryCodes).toHaveLength(10);

    const validCode = generateTotpCode(setup.secret);
    const withoutToken = [
      await api.auth.setupGenerateTwoFactor(),
      await api.auth.setupVerifyTwoFactor(validCode),
      await api.auth.setupPlexPin(),
      await api.auth.setupPlexVerify(1),
      await api.auth.setupGenerateTwoFactor('not-a-token'),
    ];
    for (const response of withoutToken) {
      expect(response.status).toBe(401);
      expect((await response.json()).detail).toBe('Invalid or expired setup token');
    }

    const wrongCode = validCode === '000000' ? '000001' : '000000';
    const rejected = await api.auth.setupVerifyTwoFactor(wrongCode, renewedBody.setupToken);
    expect(rejected.status).toBe(401);
    expect((await rejected.json()).detail).toBe('Invalid verification code');

    const verified = await api.auth.setupVerifyTwoFactor(
      generateTotpCode(setup.secret),
      renewedBody.setupToken,
    );
    expect(verified.status).toBe(200);

    const complete = await api.auth.setupComplete();
    expect(complete.status).toBe(200);

    const statusAfter = await api.auth.status();
    expect(statusAfter.status).toBe(200);
    expect((await statusAfter.json()).setupCompleted).toBe(true);

    const login = await api.auth.login(TEST_CONFIG.adminUsername, TEST_CONFIG.adminPassword);
    expect(login.status).toBe(200);
    const loginBody: LoginBody = await login.json();
    expect(loginBody.requiresTwoFactor).toBe(true);
    expect(loginBody.loginToken).toEqual(expect.any(String));
    expect(loginBody.tokens).toBeNull();

    const twoFactor = await api.auth.loginTwoFactor(
      loginBody.loginToken ?? '',
      generateTotpCode(setup.secret),
    );
    expect(twoFactor.status).toBe(200);
    const tokens: { accessToken: string; refreshToken: string; expiresIn: number } = await twoFactor.json();
    expect(tokens.accessToken).toEqual(expect.any(String));
    expect(tokens.refreshToken).toEqual(expect.any(String));

    const authedApi = new CleanuparrApi({ token: tokens.accessToken });
    const account = await authedApi.account.get();
    expect(account.status).toBe(200);
    const accountBody = await account.json();
    expect(accountBody.username).toBe(TEST_CONFIG.adminUsername);
    expect(accountBody.twoFactorEnabled).toBe(true);

    const refused = [
      await api.auth.setupAccount('another-admin', 'AnotherPassword123!'),
      await api.client.post('/api/auth/setup/2fa/generate'),
      await api.client.post('/api/auth/setup/2fa/verify', { code: '123456' }),
      await api.auth.setupComplete(),
    ];
    for (const response of refused) {
      expect(response.status).toBe(403);
      expect((await response.json()).error).toBe('Setup already completed');
    }
  });
});
