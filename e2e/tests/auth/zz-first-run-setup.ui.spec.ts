import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';
import { restartComposeService, restartAppAndWait } from '../helpers/test-lifecycle';
import { waitForApp } from '../helpers/app-api';

test.describe.serial('Auth: first-run setup page', () => {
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

  test('creates the admin, skips 2FA, completes setup and closes the page', async ({ page }) => {
    await page.goto(`${TEST_CONFIG.appUrl}/auth/setup`);
    await expect(page.getByRole('heading', { name: 'Initial Setup', exact: true })).toBeVisible({
      timeout: 15_000,
    });

    await page.getByLabel('Username', { exact: true }).fill(TEST_CONFIG.adminUsername);
    await page.getByLabel('Password', { exact: true }).fill(TEST_CONFIG.adminPassword);
    await page.getByLabel('Confirm Password', { exact: true }).fill(TEST_CONFIG.adminPassword);
    await page.getByRole('button', { name: 'Continue', exact: true }).click();

    const skip = page.getByRole('button', { name: 'Skip for now' });
    await expect(skip).toBeVisible({ timeout: 15_000 });
    await skip.click();

    await expect(page.getByRole('heading', { name: 'Link Plex Account' })).toBeVisible();
    await page.getByRole('button', { name: 'Complete Setup' }).click();

    await expect(page).toHaveURL(/\/auth\/login/, { timeout: 15_000 });
    await expect(page.getByRole('heading', { name: 'Sign In', exact: true })).toBeVisible();

    await page.goto(`${TEST_CONFIG.appUrl}/auth/setup`);
    await expect(page).toHaveURL(/\/auth\/login/, { timeout: 15_000 });

    const status = await (await api.auth.status()).json();
    expect(status.setupCompleted).toBe(true);
  });
});
