import { test, expect, type Page } from '@playwright/test';
import {
  loginAndGotoSettings,
  toggle,
  numberInput,
  addChip,
  isToggleOn,
  ensureToggle,
  ensureAccordionExpanded,
  saveSettings,
  expectGuardOnLeave,
  expectNoGuardOnLeave,
} from '../helpers/ui';
import { loginAndGetToken } from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';
import { TEST_CONFIG } from '../helpers/test-config';

// Behavior-parity spec for the General settings form (Signal Forms migration).
test.describe('General Settings UI', () => {
  const ignoredChip = (page: Page, value: string) =>
    page.locator('app-chip-input').filter({ hasText: 'Ignored Downloads' }).locator('.chip').filter({ hasText: value });


  test('local auth and forwarded headers toggles reveal the trusted networks', async ({ page }) => {
    await loginAndGotoSettings(page, 'general');
    const networks = page.locator('app-chip-input').filter({ hasText: 'Additional Trusted Networks' });

    await expect(toggle(page, 'Trust Forwarded Headers')).toBeVisible();
    await expect(networks).toHaveCount(0);

    await toggle(page, 'Disable Authentication for Local Addresses').click();
    await expect(toggle(page, 'Trust Forwarded Headers')).toBeVisible();
    await expect(networks).toBeVisible();

    await toggle(page, 'Disable Authentication for Local Addresses').click();
    await expect(toggle(page, 'Trust Forwarded Headers')).toBeVisible();
    await expect(networks).toHaveCount(0);

    await toggle(page, 'Trust Forwarded Headers').click();
    await expect(networks).toBeVisible();
  });

  test('saves Trust Forwarded Headers while the login stays on for local addresses', async ({ page }) => {
    const api = new CleanuparrApi({ token: await loginAndGetToken() });
    try {
      await loginAndGotoSettings(page, 'general');
      expect(await isToggleOn(toggle(page, 'Disable Authentication for Local Addresses'))).toBe(false);
      await ensureToggle(toggle(page, 'Trust Forwarded Headers'), true);

      await page.getByRole('button', { name: 'Save Settings' }).click();
      const prompt = page.getByRole('dialog').filter({ hasText: 'Password' });
      await prompt.getByLabel('Password', { exact: true }).fill(TEST_CONFIG.adminPassword);
      const saved = page.waitForResponse(
        (r) => r.url().endsWith('/api/configuration/general') && r.request().method() === 'PUT',
      );
      await prompt.getByRole('button', { name: 'Continue' }).click();
      expect((await saved).status()).toBe(200);

      await page.reload();
      await expect(toggle(page, 'Trust Forwarded Headers')).toBeVisible();
      expect(await isToggleOn(toggle(page, 'Trust Forwarded Headers'))).toBe(true);
      expect(await isToggleOn(toggle(page, 'Disable Authentication for Local Addresses'))).toBe(false);
    } finally {
      await api.general.setAuthBypass({
        disableAuthForLocalAddresses: false,
        trustForwardedHeaders: false,
        trustedNetworks: [],
      });
    }
  });

  test('strike inactivity window enforces its max bound', async ({ page }) => {
    await loginAndGotoSettings(page, 'general');

    const fieldEl = page.locator('app-number-input').filter({ hasText: 'Strike Inactivity Window' });
    await numberInput(page, 'Strike Inactivity Window').fill('200');
    await expect(fieldEl.getByText(/168/)).toBeVisible();

    await numberInput(page, 'Strike Inactivity Window').fill('24');
    await expect(fieldEl.getByText(/168/)).toHaveCount(0);
  });

  test('a fractional HTTP timeout rounds to a whole number on blur and saves', async ({ page }) => {
    const api = new CleanuparrApi({ token: await loginAndGetToken() });
    const original = await api.general.getJsonConfig();
    try {
      await loginAndGotoSettings(page, 'general');
      const timeout = numberInput(page, 'Timeout');
      await timeout.fill('24.5');
      await timeout.press('Tab');
      await expect(timeout).toHaveValue('25');

      await saveSettings(page, 'general');
      const saved = await api.general.getJsonConfig();
      expect(saved.httpTimeout).toBe(25);
    } finally {
      const restored = await api.general.updateConfig(original);
      expect(restored.ok).toBe(true);
    }
  });

  test('unsaved-changes guard fires when dirty and clears after revert', async ({ page }) => {
    await loginAndGotoSettings(page, 'general');

    await toggle(page, 'Dry Run Mode').click();
    await expectGuardOnLeave(page);

    await toggle(page, 'Dry Run Mode').click();
    await expectNoGuardOnLeave(page);
  });

  test('archive disabled saves the retained archive count instead of an empty hidden field', async ({ page }) => {
    const api = new CleanuparrApi({ token: await loginAndGetToken() });
    const original = await api.general.getJsonConfig();
    try {
      await loginAndGotoSettings(page, 'general');
      await ensureAccordionExpanded(page, 'Logging', toggle(page, 'Archive Enabled'));
      await ensureToggle(toggle(page, 'Archive Enabled'), true);
      const count = numberInput(page, 'Archive Retained Count');
      await expect(count).toBeVisible();
      const retained = await count.inputValue();

      await count.fill('');
      await ensureToggle(toggle(page, 'Archive Enabled'), false);
      await expect(count).toHaveCount(0);
      await saveSettings(page, 'general');

      await page.reload();
      await ensureAccordionExpanded(page, 'Logging', toggle(page, 'Archive Enabled'));
      await ensureToggle(toggle(page, 'Archive Enabled'), true);
      await expect(numberInput(page, 'Archive Retained Count')).toHaveValue(retained);
    } finally {
      const restored = await api.general.updateConfig(original);
      expect(restored.ok).toBe(true);
    }
  });

  test('saved general settings survive a reload', async ({ page }) => {
    const ignored = `ui-ignored-${Date.now()}`;
    await loginAndGotoSettings(page, 'general');

    const bannerBefore = await isToggleOn(toggle(page, 'Display Support Banner'));
    const windowBefore = await numberInput(page, 'Strike Inactivity Window').inputValue();
    // The field is bounded 1..168, so pick a value that always differs from the saved one.
    const windowAfter = windowBefore === '42' ? '24' : '42';

    await toggle(page, 'Display Support Banner').click();
    await numberInput(page, 'Strike Inactivity Window').fill(windowAfter);
    await addChip(page, 'Ignored Downloads', ignored);
    await saveSettings(page, 'general');

    // The save above is the first persisted change, so everything past it restores in `finally`.
    // The app container is only restarted between spec folders, so a leak here reaches the rest of them.
    try {
      await page.reload();
      await expect(toggle(page, 'Display Support Banner')).toHaveAttribute('aria-checked', String(!bannerBefore));
      await expect(numberInput(page, 'Strike Inactivity Window')).toHaveValue(windowAfter);
      await expect(ignoredChip(page, ignored)).toBeVisible();
    } finally {
      await page.reload();
      await ensureToggle(toggle(page, 'Display Support Banner'), bannerBefore);
      await numberInput(page, 'Strike Inactivity Window').fill(windowBefore);
      // The chip is gone when it failed to persist, and clicking a missing Remove would
      // time out and hide the real assertion error.
      if (await ignoredChip(page, ignored).count()) {
        await ignoredChip(page, ignored).getByRole('button', { name: 'Remove' }).click();
      }
      await saveSettings(page, 'general');
    }
  });
});
