import { test, expect } from '@playwright/test';
import {
  ensureToggle,
  expectGuardOnLeave,
  expectNoGuardOnLeave,
  fillPasswordPrompt,
  loginAndGotoSettings,
  navLink,
  textInput,
  toggle,
} from '../helpers/ui';
import { CleanuparrApi } from '../helpers/api';
import { runCleanup } from '../helpers/download-cleaner';
import { generateTotpCode } from '../helpers/totp';
import { TEST_CONFIG } from '../helpers/test-config';

// Behavior-parity spec for the non-OIDC Account settings sections.
// (OIDC is covered separately in oidc-settings-ui.spec.ts.)
// Establishes coverage before the account-settings component is refactored.
test.describe('Account Settings UI', () => {
  test('renders the account section cards', async ({ page }) => {
    await loginAndGotoSettings(page, 'account');
    for (const title of ['Change Username', 'Change Password', 'Two-Factor Authentication', 'API Key', 'Plex Integration']) {
      await expect(page.locator('app-card').filter({ hasText: title })).toBeVisible();
    }
  });

  test('username change prefills the current name and reports an unchanged name', async ({ page }) => {
    await loginAndGotoSettings(page, 'account');
    const card = page.locator('app-card').filter({ hasText: 'Change Username' });

    await expect(textInput(card, 'New Username')).toHaveValue(TEST_CONFIG.adminUsername);

    const submit = card.getByRole('button', { name: 'Change Username' });
    await expect(submit).toBeDisabled();

    await textInput(card, 'New Username').click();
    await textInput(card, 'Current Password').fill(TEST_CONFIG.adminPassword);

    await expect(card.getByText('New username must be different from the current username')).toBeVisible();
    await expect(submit).toBeDisabled();
  });

  test('username change enables submit once both fields are valid', async ({ page }) => {
    await loginAndGotoSettings(page, 'account');
    const card = page.locator('app-card').filter({ hasText: 'Change Username' });
    const submit = card.getByRole('button', { name: 'Change Username' });

    await textInput(card, 'New Username').fill('someone-else');
    await textInput(card, 'Current Password').fill(TEST_CONFIG.adminPassword);

    await expect(submit).toBeEnabled();
  });

  test('username change reports a name shorter than three characters', async ({ page }) => {
    await loginAndGotoSettings(page, 'account');
    const card = page.locator('app-card').filter({ hasText: 'Change Username' });

    await textInput(card, 'New Username').fill('ab');
    await textInput(card, 'Current Password').click();

    await expect(card.getByText('Username must be at least 3 characters')).toBeVisible();
    await expect(card.getByRole('button', { name: 'Change Username' })).toBeDisabled();
  });

  test('one wrong current password is reported as wrong, not as too many attempts', async ({ page }) => {
    await loginAndGotoSettings(page, 'account');
    const card = page.locator('app-card').filter({ hasText: 'Change Password' });
    const submit = card.getByRole('button', { name: 'Change Password' });

    await textInput(card, 'Current Password').fill('not-the-password');
    await card.getByRole('textbox', { name: 'New Password', exact: true }).fill('An0ther-passw0rd');
    await textInput(card, 'Confirm New Password').fill('An0ther-passw0rd');
    await submit.click();

    // The wait lasts two seconds, so look for it first.
    await expect(card.getByText(/^Try again in \d+s$/)).toBeVisible();
    await expect(page.getByText('Current password is incorrect')).toBeVisible();
    await expect(page.getByText('Too many failed attempts')).toHaveCount(0);

    // Later tests log in again, so wait until the account is unlocked.
    await expect(submit).toBeEnabled({ timeout: 10_000 });
  });

  test('API key reveal toggles between masked and revealed', async ({ page }) => {
    await loginAndGotoSettings(page, 'account');
    const card = page.locator('app-card').filter({ hasText: 'API Key' });

    await expect(card.getByRole('button', { name: 'Reveal' })).toBeVisible();
    await expect(card.getByRole('button', { name: 'Copy' })).toHaveCount(0);

    await card.getByRole('button', { name: 'Reveal' }).click();
    await fillPasswordPrompt(page);
    await expect(card.getByRole('button', { name: 'Hide' })).toBeVisible();
    await expect(card.getByRole('button', { name: 'Copy' })).toBeVisible();

    await card.getByRole('button', { name: 'Hide' }).click();
    await expect(card.getByRole('button', { name: 'Reveal' })).toBeVisible();
  });

  test('2FA enable button is gated on a password', async ({ page }) => {
    await loginAndGotoSettings(page, 'account');
    const card = page.locator('app-card').filter({ hasText: 'Two-Factor Authentication' });

    await expect(card.getByText('Disabled', { exact: true })).toBeVisible();
    const enableBtn = card.getByRole('button', { name: 'Enable 2FA' });
    await expect(enableBtn).toBeDisabled();

    await textInput(card, 'Password').fill('a-password');
    await expect(enableBtn).toBeEnabled();
  });

  test('enabling 2FA keeps the recovery codes and unsaved OIDC edits on screen', async ({ page }, testInfo) => {
    await loginAndGotoSettings(page, 'account');
    const card = page.locator('app-card').filter({ hasText: 'Two-Factor Authentication' });
    const oidc = page.locator('app-card').filter({ hasText: 'OIDC / SSO' });
    await ensureToggle(toggle(oidc, 'Enable OIDC'), true);
    await textInput(oidc, 'Provider Name').fill('Unsaved provider');

    await textInput(card, 'Password').fill(TEST_CONFIG.adminPassword);
    await card.getByRole('button', { name: 'Enable 2FA' }).click();
    await expect(card.locator('.recovery-code').first()).toBeVisible();
    const codes = await card.locator('.recovery-code').allTextContents();
    await card.getByText("Can't scan? Enter manually").click();
    const secret = (await card.locator('.qr-secret').textContent())!.trim();

    try {
      await textInput(card, 'Verification Code').fill(generateTotpCode(secret));
      const reloads = ['/api/account', '/api/account/oidc'].map((path) =>
        page.waitForResponse((r) => r.url().endsWith(path) && r.request().method() === 'GET'),
      );
      const [, ...responses] = await Promise.all([
        card.getByRole('button', { name: 'Verify & Enable 2FA' }).click(),
        ...reloads,
      ]);
      for (const response of responses) {
        expect(response.ok()).toBe(true);
        await response.finished();
      }
      // Two frames give Angular time to render the reloaded data.
      await page.evaluate(() => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(done))));
      await expect(card.getByText('Active', { exact: true })).toBeVisible();
      expect(await card.locator('.recovery-code').allTextContents()).toEqual(codes);
      await expect(textInput(oidc, 'Provider Name')).toHaveValue('Unsaved provider');
    } finally {
      await runCleanup(testInfo, [async () => {
        const token = await page.evaluate(() => localStorage.getItem('access_token'));
        const { account } = new CleanuparrApi({ token: token! });
        const current = await account.get();
        expect(current.ok).toBe(true);
        if (!(await current.json()).twoFactorEnabled) {
          return;
        }
        const disabled = await account.disable2fa(TEST_CONFIG.adminPassword, codes[0].trim());
        expect(disabled.ok).toBe(true);
      }]);
    }
  });

  test('unsaved OIDC edits guard leaving the page while other card input does not', async ({ page }) => {
    await loginAndGotoSettings(page, 'account');
    const token = await page.evaluate(() => localStorage.getItem('access_token')!);
    const api = new CleanuparrApi({ token });
    const originalResponse = await api.account.getOidcConfig();
    expect(originalResponse.ok).toBe(true);
    const original = (await originalResponse.json()) as Record<string, unknown>;

    try {
      const usernameCard = page.locator('app-card').filter({ hasText: 'Change Username' });
      await textInput(usernameCard, 'New Username').fill('someone-else');
      await expectNoGuardOnLeave(page, 'General');

      await page.goto('/settings/account');
      const oidcCard = page.locator('app-card').filter({ hasText: 'OIDC / SSO' });
      const providerName = textInput(oidcCard, 'Provider Name');
      await expect(providerName).toHaveValue(original['providerName'] as string);
      await providerName.fill('Unsaved Provider');
      await expectGuardOnLeave(page, 'General');
      await expect(providerName).toHaveValue('Unsaved Provider');

      await navLink(page, 'General').click();
      const dialog = page.getByRole('alertdialog', { name: 'Unsaved Changes' });
      await expect(dialog).toBeVisible({ timeout: 5_000 });
      await dialog.getByRole('button', { name: 'Leave', exact: true }).click();
      await expect(page).toHaveURL(/\/settings\/general/, { timeout: 5_000 });
    } finally {
      const restored = await api.account.updateOidcConfig(original);
      expect(restored.ok).toBe(true);
    }
  });

  test('Plex integration offers linking when not linked', async ({ page }) => {
    await loginAndGotoSettings(page, 'account');
    const card = page.locator('app-card').filter({ hasText: 'Plex Integration' });
    await expect(card.getByRole('button', { name: 'Link Plex Account' })).toBeVisible();
  });
});
