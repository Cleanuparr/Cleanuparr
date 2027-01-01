import { test, expect } from '../fixtures/base';
import { gotoSettings, loginViaBrowser } from '../helpers/ui';

test.describe('Auth: refresh in two tabs', () => {
  test('two tabs that refresh at the same moment both stay signed in', async ({ page, context }) => {
    await loginViaBrowser(page);
    const otherTab = await context.newPage();
    await gotoSettings(otherTab, 'general');
    await expect(otherTab.getByRole('button', { name: 'Logout' })).toBeVisible();

    const statuses: number[] = [];
    context.on('response', (response) => {
      if (response.url().endsWith('/api/auth/refresh')) {
        statuses.push(response.status());
      }
    });

    let waiting = 0;
    let sendBoth!: () => void;
    const bothWaiting = new Promise<void>((resolve) => {
      sendBoth = resolve;
    });
    await context.route('**/api/auth/refresh', async (route) => {
      waiting++;
      if (waiting === 2) {
        sendBoth();
      }
      await bothWaiting;
      await route.continue();
    });

    await page.evaluate(() => {
      const expiresSoon = Math.floor(Date.now() / 1000) + 20;
      const payload = btoa(JSON.stringify({ exp: expiresSoon })).replace(/=+$/, '');
      localStorage.setItem('access_token', `eyJhbGciOiJIUzI1NiJ9.${payload}.signature`);
    });

    await Promise.all(
      [page, otherTab].map(async (tab) => {
        const strikesLoaded = tab.waitForResponse(
          (response) => response.url().includes('/api/strikes') && response.ok(),
        );
        await tab.getByRole('link', { name: 'Strikes' }).click();
        await strikesLoaded;
      }),
    );

    expect([...statuses].sort()).toEqual([200, 401]);
    for (const tab of [page, otherTab]) {
      await tab.reload();
      await expect(tab.getByRole('button', { name: 'Logout' })).toBeVisible();
      await expect(tab).toHaveURL(/\/strikes/);
    }
  });
});
