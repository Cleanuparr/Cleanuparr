import { test, expect } from '../fixtures/base';
import { gotoSettings, loginViaBrowser } from '../helpers/ui';

test.describe('Auth: logout in another tab', () => {
  test('a second open tab goes to the login page without a reload', async ({ page, context }) => {
    await loginViaBrowser(page);
    const otherTab = await context.newPage();
    await gotoSettings(otherTab, 'general');
    await expect(otherTab.getByRole('button', { name: 'Logout' })).toBeVisible();

    const failedRequests: string[] = [];
    otherTab.on('response', (response) => {
      if (response.status() === 401) {
        failedRequests.push(response.url());
      }
    });

    await page.getByRole('button', { name: 'Logout' }).click();
    await expect(page).toHaveURL(/\/auth\/login/);

    await expect(otherTab).toHaveURL(/\/auth\/login/);
    await expect(otherTab.getByRole('button', { name: 'Logout' })).toBeHidden();
    expect(failedRequests).toEqual([]);

    await loginViaBrowser(otherTab);
    await expect(otherTab.getByRole('button', { name: 'Logout' })).toBeVisible();
  });
});
