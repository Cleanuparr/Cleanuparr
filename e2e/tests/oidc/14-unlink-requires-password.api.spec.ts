import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';
import { currentPasswordHeaders } from '../helpers/current-password';
import { fillPasswordPrompt, loginViaBrowser } from '../helpers/ui';

async function adminApi(): Promise<CleanuparrApi> {
  const api = new CleanuparrApi();
  const tokens = await api.auth.loginAndCaptureTokens(
    TEST_CONFIG.adminUsername,
    TEST_CONFIG.adminPassword,
  );
  api.setToken(tokens.accessToken);
  return api;
}

test.describe.serial('OIDC: unlinking requires the current password', () => {
  test('unlink without or with a wrong password keeps the linked account', async ({ page }) => {
    await loginViaBrowser(page);
    await page.goto(`${TEST_CONFIG.appUrl}/settings/account`);
    await page.getByText('OIDC / SSO').click();

    const subject = page.locator('.oidc-link-section__subject');
    if (!(await subject.isVisible().catch(() => false))) {
      await page.getByRole('button', { name: /link account|re-link/i }).click();
      await fillPasswordPrompt(page);
      await expect(page).toHaveURL(/localhost:8080/, { timeout: 10_000 });
      await page.locator('#username').waitFor({ state: 'visible', timeout: 5_000 });
      await page.locator('#username').fill(TEST_CONFIG.oidcUsername);
      await page.locator('#password').fill(TEST_CONFIG.oidcPassword);
      await page.locator('#kc-login').click();
      await expect(page).toHaveURL(/\/settings\/account/, { timeout: 15_000 });
    }

    await expect(subject).toBeVisible({ timeout: 5_000 });
    const linkedSubject = (await subject.textContent())!.trim();

    const api = await adminApi();
    const without = await api.client.delete('/api/account/oidc/link');
    expect(without.status).toBe(403);
    expect((await without.json()).code).toBe('password_required');
    expect((await (await api.account.getOidcConfig()).json()).authorizedSubject).toBe(linkedSubject);

    const wrong = await api.client.request('/api/account/oidc/link', {
      method: 'DELETE',
      headers: currentPasswordHeaders('wrong-password'),
    });
    expect(wrong.status).toBe(403);
    const wrongBody = await wrong.json();
    expect(wrongBody.code).toBe('password_required');
    expect(wrongBody.detail).toBe('Invalid password');
    expect((await (await api.account.getOidcConfig()).json()).authorizedSubject).toBe(linkedSubject);

    await new Promise((resolve) => setTimeout(resolve, (wrongBody.retryAfterSeconds ?? 2) * 1000 + 300));
  });
});
