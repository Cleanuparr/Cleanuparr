import type { Page } from '@playwright/test';
import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { rotateSigningKey } from '../helpers/keycloak';

async function loginWithKeycloak(page: Page): Promise<void> {
  await page.goto(`${TEST_CONFIG.appUrl}/auth/login`);
  const oidcButton = page.getByRole('button', { name: /sign in with/i });
  await expect(oidcButton).toBeVisible({ timeout: 10_000 });
  await oidcButton.click();
  await expect(page).toHaveURL(/localhost:8080/, { timeout: 10_000 });

  await page.locator('#username').waitFor({ state: 'visible', timeout: 5_000 });
  await page.locator('#username').fill(TEST_CONFIG.oidcUsername);
  await page.locator('#password').fill(TEST_CONFIG.oidcPassword);
  await page.locator('#kc-login').click();

  await expect(page).toHaveURL(/\/dashboard/, { timeout: 15_000 });
}

async function clearSession(page: Page): Promise<void> {
  await page.evaluate(() => {
    window.localStorage.clear();
    window.sessionStorage.clear();
  });
  await page.context().clearCookies();
}

test.describe.serial('OIDC: signing key rotation', () => {
  test('login succeeds at the first try after the provider rotates its signing key', async ({
    page,
  }) => {
    await loginWithKeycloak(page);

    const rotation = await rotateSigningKey();
    try {
      await clearSession(page);
      await loginWithKeycloak(page);
    } finally {
      await rotation.restore();
    }
  });
});
