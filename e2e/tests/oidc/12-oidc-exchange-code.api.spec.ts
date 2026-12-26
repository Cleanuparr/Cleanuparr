import { test, expect, TEST_CONFIG } from '../fixtures/base';

test.describe.serial('OIDC: one-time exchange code', () => {
  test('exchange code works once and is rejected on reuse', async ({ page }) => {
    await page.goto(`${TEST_CONFIG.appUrl}/auth/login`);
    await page.getByRole('button', { name: /sign in with/i }).click();
    await expect(page).toHaveURL(/localhost:8080/, { timeout: 10_000 });

    await page.locator('#username').waitFor({ state: 'visible', timeout: 5_000 });
    await page.locator('#username').fill(TEST_CONFIG.oidcUsername);
    await page.locator('#password').fill(TEST_CONFIG.oidcPassword);
    const exchangeResponse = page.waitForResponse('**/api/auth/oidc/exchange');
    await page.locator('#kc-login').click();

    const exchange = await exchangeResponse;
    const { code } = exchange.request().postDataJSON() as { code: string };
    expect(code).toBeTruthy();
    expect(exchange.status()).toBe(200);
    const tokens = await exchange.json();
    expect(tokens.accessToken).toBeTruthy();
    expect(tokens.refreshToken).toBeTruthy();
    expect(tokens.expiresIn).toBeGreaterThan(0);

    const account = await fetch(`${TEST_CONFIG.appUrl}/api/account`, {
      headers: { Authorization: `Bearer ${tokens.accessToken}` },
    });
    expect(account.status).toBe(200);

    const reused = await fetch(`${TEST_CONFIG.appUrl}/api/auth/oidc/exchange`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ code }),
    });
    expect(reused.status).toBe(404);
    expect((await reused.json()).detail).toBe('Invalid or expired code');
  });
});
