import { test, expect } from '../fixtures/base';
import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken } from '../helpers/app-api';
import { loginAndGotoSettings, toggle } from '../helpers/ui';

test.describe('Auth: logout with unsaved changes', () => {
  let displaySupportBanner: unknown;

  test.beforeEach(async () => {
    const api = new CleanuparrApi({ token: await loginAndGetToken() });
    ({ displaySupportBanner } = await api.general.getJsonConfig());
  });

  test.afterEach(async () => {
    const api = new CleanuparrApi({ token: await loginAndGetToken() });
    await api.general.patch({ displaySupportBanner });
  });

  test('staying keeps the session so the changes can be saved, leaving logs out', async ({ page }) => {
    await loginAndGotoSettings(page, 'general');
    const banner = toggle(page, 'Display Support Banner');
    await banner.click();

    await page.getByRole('button', { name: 'Logout' }).click();
    await page.getByRole('button', { name: 'Stay' }).click();
    await expect(page).toHaveURL(/\/settings\/general/);

    const saved = page.waitForResponse(
      (response) => response.request().method() === 'PUT' && response.url().endsWith('/api/configuration/general'),
    );
    await page.getByRole('button', { name: 'Save Settings' }).click();
    expect((await saved).status()).toBe(200);
    const api = new CleanuparrApi({ token: await loginAndGetToken() });
    expect((await api.general.getJsonConfig()).displaySupportBanner).toBe(!displaySupportBanner);

    await banner.click();
    await page.getByRole('button', { name: 'Logout' }).click();
    await page.getByRole('button', { name: 'Leave' }).click();
    await expect(page).toHaveURL(/\/auth\/login/);
    expect(await page.evaluate(() => localStorage.getItem('refresh_token'))).toBeNull();

    await page.goto('/settings/general');
    await expect(page).toHaveURL(/\/auth\/login/);
  });
});
