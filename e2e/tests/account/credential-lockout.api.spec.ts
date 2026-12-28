import { test, expect, TEST_CONFIG } from '../fixtures/base';

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

async function waitOutLockout(response: Response): Promise<void> {
  const body = await response.clone().json();
  const seconds = body.retryAfterSeconds ?? 2;
  await sleep(seconds * 1000 + 300);
}

test.describe.serial('Account — credential lockout across actions', () => {
  test('wrong password attempts count across password, username and 2FA setup', async ({
    api,
    anonymousApi,
  }) => {
    const wrongPassword = await api.account.changePassword('wrong-password', 'NewPassword123!@');
    expect(wrongPassword.status).toBe(400);
    const wrongPasswordBody = await wrongPassword.json();
    expect(wrongPasswordBody.detail).toBe('Current password is incorrect');
    expect(wrongPasswordBody.retryAfterSeconds).toBeGreaterThan(0);

    const lockedUsername = await api.account.changeUsername(TEST_CONFIG.adminPassword, 'renamed-admin');
    expect(lockedUsername.status).toBe(429);
    expect((await lockedUsername.json()).detail).toBe('Account is locked');

    const lockedEnable = await api.account.enable2fa(TEST_CONFIG.adminPassword);
    expect(lockedEnable.status).toBe(429);
    expect((await lockedEnable.json()).detail).toBe('Account is locked');

    await waitOutLockout(wrongPassword);

    const account = await (await api.account.get()).json();
    expect(account.username).toBe(TEST_CONFIG.adminUsername);
    expect(account.twoFactorEnabled).toBe(false);

    const relogin = await anonymousApi.auth.login(TEST_CONFIG.adminUsername, TEST_CONFIG.adminPassword);
    expect(relogin.status).toBe(200);
  });

  test('a locked out right-password request is refused and changes nothing', async ({
    api,
    anonymousApi,
  }) => {
    const wrong = await api.account.enable2fa('wrong-password');
    expect(wrong.status).toBe(400);
    const wrongBody = await wrong.json();
    expect(wrongBody.detail).toBe('Incorrect password');
    expect(wrongBody.retryAfterSeconds).toBeGreaterThan(0);

    const lockedPassword = await api.account.changePassword(
      TEST_CONFIG.adminPassword,
      'ShouldNotApply123!',
    );
    expect(lockedPassword.status).toBe(429);
    expect((await lockedPassword.json()).detail).toBe('Account is locked');

    const lockedUsername = await api.account.changeUsername(TEST_CONFIG.adminPassword, 'renamed-admin');
    expect(lockedUsername.status).toBe(429);

    await waitOutLockout(wrong);

    const relogin = await anonymousApi.auth.login(TEST_CONFIG.adminUsername, TEST_CONFIG.adminPassword);
    expect(relogin.status).toBe(200);

    const newLogin = await anonymousApi.auth.login(TEST_CONFIG.adminUsername, 'ShouldNotApply123!');
    expect(newLogin.status).toBe(401);
    await waitOutLockout(newLogin);

    const reset = await anonymousApi.auth.login(TEST_CONFIG.adminUsername, TEST_CONFIG.adminPassword);
    expect(reset.status).toBe(200);

    const account = await (await api.account.get()).json();
    expect(account.username).toBe(TEST_CONFIG.adminUsername);
    expect(account.twoFactorEnabled).toBe(false);
  });
});
