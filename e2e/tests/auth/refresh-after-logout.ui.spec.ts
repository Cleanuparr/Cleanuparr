import { test, expect } from '../fixtures/base';
import { loginViaBrowser } from '../helpers/ui';

test.describe('Auth: refresh answer after logout', () => {
  test('a late refresh reply does not sign the user back in', async ({ page }) => {
    await loginViaBrowser(page);

    let releaseAnswer!: () => void;
    const answerReleased = new Promise<void>((resolve) => {
      releaseAnswer = resolve;
    });
    let lateRefreshToken = '';
    let refreshStarted!: () => void;
    const refreshStartedPromise = new Promise<void>((resolve) => {
      refreshStarted = resolve;
    });

    await page.route('**/api/auth/refresh', async (route) => {
      const response = await route.fetch();
      lateRefreshToken = (await response.json()).refreshToken;
      refreshStarted();
      await answerReleased;
      await route.fulfill({ response });
    });

    await page.evaluate(() => {
      const expiresSoon = Math.floor(Date.now() / 1000) + 30;
      const encode = (value: unknown) =>
        btoa(JSON.stringify(value)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
      localStorage.setItem(
        'access_token',
        `eyJhbGciOiJIUzI1NiJ9.${encode({ exp: expiresSoon })}.signature`,
      );
      document.dispatchEvent(new Event('visibilitychange'));
    });
    await refreshStartedPromise;

    await page.getByRole('button', { name: 'Logout' }).click();
    await expect(page).toHaveURL(/\/auth\/login/, { timeout: 15_000 });

    const lateTokenRevoked = page
      .waitForRequest(
        (request) =>
          request.url().endsWith('/api/auth/logout') &&
          request.postDataJSON().refreshToken === lateRefreshToken,
      )
      .catch(() => null);
    const lateTokenStored = page
      .waitForFunction(() => localStorage.getItem('access_token') !== null)
      .catch(() => null);
    releaseAnswer();
    await Promise.race([lateTokenRevoked, lateTokenStored]);

    expect(await page.evaluate(() => localStorage.getItem('access_token'))).toBeNull();
    await page.reload();
    await expect(page).toHaveURL(/\/auth\/login/, { timeout: 15_000 });

    const stored = await page.evaluate(() => ({
      access: localStorage.getItem('access_token'),
      refresh: localStorage.getItem('refresh_token'),
    }));
    expect(stored).toEqual({ access: null, refresh: null });
  });
});
