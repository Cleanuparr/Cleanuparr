import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';
import { generateTotpCode } from '../helpers/totp';

interface TwoFactorSetup {
  secret: string;
  recoveryCodes: string[];
}

async function enableTwoFactor(api: CleanuparrApi): Promise<TwoFactorSetup> {
  const enable = await api.account.enable2fa(TEST_CONFIG.adminPassword);
  expect(enable.ok).toBe(true);
  const setup: TwoFactorSetup = await enable.json();

  const verify = await api.account.enable2faVerify(generateTotpCode(setup.secret));
  expect(verify.ok).toBe(true);
  return setup;
}

async function isTwoFactorEnabled(api: CleanuparrApi): Promise<boolean> {
  const account = await (await api.account.get()).json();
  return account.twoFactorEnabled;
}

async function waitForLockoutExpiry(retryAfterSeconds: number): Promise<void> {
  await new Promise((resolve) => setTimeout(resolve, retryAfterSeconds * 1000 + 500));
}

async function disableWithRetry(api: CleanuparrApi, secret: string): Promise<void> {
  for (let attempt = 0; attempt < 3; attempt++) {
    const res = await api.account.disable2fa(TEST_CONFIG.adminPassword, generateTotpCode(secret));
    if (res.ok) {
      return;
    }
    const body = await res.clone().json().catch(() => ({}) as { retryAfterSeconds?: number });
    if (res.status !== 429) {
      expect(res.status, await res.text()).toBe(200);
      return;
    }
    await waitForLockoutExpiry(body.retryAfterSeconds ?? 2);
  }
}

test.describe('Account: 2FA wrong password', () => {
  test('wrong password changes nothing on disable and regenerate', async ({ api }) => {
    const setup = await enableTwoFactor(api);

    try {
      const wrongDisable = await api.account.disable2fa(
        'wrong-password',
        generateTotpCode(setup.secret),
      );
      expect(wrongDisable.status).toBe(400);
      const wrongDisableBody = await wrongDisable.json();
      expect(wrongDisableBody.detail).toBe('Incorrect password');
      expect(await isTwoFactorEnabled(api)).toBe(true);

      await waitForLockoutExpiry(wrongDisableBody.retryAfterSeconds ?? 2);

      const wrongRegenerate = await api.account.regenerate2fa(
        'wrong-password',
        generateTotpCode(setup.secret),
      );
      expect(wrongRegenerate.status).toBe(400);
      const wrongRegenerateBody = await wrongRegenerate.json();
      expect(wrongRegenerateBody.detail).toBe('Incorrect password');
      expect(await isTwoFactorEnabled(api)).toBe(true);

      await waitForLockoutExpiry(wrongRegenerateBody.retryAfterSeconds ?? 4);

      const disable = await api.account.disable2fa(
        TEST_CONFIG.adminPassword,
        generateTotpCode(setup.secret),
      );
      expect(disable.status).toBe(200);
      expect(await isTwoFactorEnabled(api)).toBe(false);
    } finally {
      if (await isTwoFactorEnabled(api).catch(() => false)) {
        await disableWithRetry(api, setup.secret).catch(() => undefined);
      }
    }
  });
});
