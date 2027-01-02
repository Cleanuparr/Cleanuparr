import { test, expect, type Page } from '@playwright/test';
import { addChip, loginAndGotoSettings, selectOption } from '../helpers/ui';
import { loginAndGetToken } from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';

// Behavior-parity spec for the Notifications provider modal (discriminated union over provider type).
test.describe('Notifications UI', () => {
  async function openProvider(page: Page, providerName: string) {
    await page.getByRole('button', { name: 'Add Provider' }).click();
    const selection = page.getByRole('dialog', { name: 'Add Notification Provider' });
    await expect(selection).toBeVisible();
    await selection.locator('button.provider-card').filter({ hasText: providerName }).click();
    const modal = page.getByRole('dialog', { name: `Add ${providerName} Provider` });
    await expect(modal).toBeVisible();
    return modal;
  }

  test('Discord modal shows webhook field and gates Save on required fields', async ({ page }) => {
    await loginAndGotoSettings(page, 'notifications');
    const modal = await openProvider(page, 'Discord');

    const webhook = modal.locator('app-input').filter({ hasText: 'Webhook URL' });
    await expect(webhook).toBeVisible();

    const save = modal.getByRole('button', { name: 'Save' });
    await expect(save).toBeDisabled();

    await modal.locator('app-input').first().locator('input').fill('My Discord'); // Name
    await webhook.locator('input').fill('https://discord.com/api/webhooks/123/abc');
    await expect(save).toBeEnabled();
  });

  test('Notifiarr rejects an empty or non-numeric channel ID before Save and Test', async ({ page }) => {
    const name = `E2E Notifiarr ${Date.now()}`;
    try {
      await loginAndGotoSettings(page, 'notifications');
      const modal = await openProvider(page, 'Notifiarr');

      await modal.locator('app-input').first().locator('input').fill(name);
      await modal.locator('app-input').filter({ hasText: 'API Key' }).locator('input').fill('notifiarr-key-12345');

      const channel = modal.locator('app-input').filter({ hasText: 'Channel ID' });
      const channelInput = channel.locator('input');
      const save = modal.getByRole('button', { name: 'Save' });
      const testButton = modal.getByRole('button', { name: 'Test' });

      await expect(save).toBeDisabled();
      await expect(testButton).toBeDisabled();

      await channelInput.fill('channel1');
      await page.keyboard.press('Tab');
      await expect(channel.locator('.input-error')).toHaveText('Channel ID must be a valid numeric ID');
      await expect(save).toBeDisabled();
      await expect(testButton).toBeDisabled();

      await channelInput.fill('');
      await channelInput.focus();
      await page.keyboard.press('Tab');
      await expect(channel.locator('.input-error')).toHaveText('Channel ID is required');

      await channelInput.fill(' 123456789012345678 ');
      await expect(channel.locator('.input-error')).toHaveCount(0);
      await expect(save).toBeEnabled();
      await expect(testButton).toBeEnabled();

      await save.click();
      await expect(modal).toBeHidden({ timeout: 10_000 });
      await expect(page.getByText('Provider added')).toBeVisible({ timeout: 5_000 });

      const api = new CleanuparrApi({ token: await loginAndGetToken() });
      const list = (await (await api.notifications.list()).json()) as {
        providers: { name: string; configuration: { channelId: string } }[];
      };
      expect(list.providers.find((provider) => provider.name === name)?.configuration.channelId).toBe('123456789012345678');
    } finally {
      const api = new CleanuparrApi({ token: await loginAndGetToken() });
      const list = (await (await api.notifications.list()).json()) as {
        providers: { id: string; name: string }[];
      };
      const created = list.providers.find((provider) => provider.name === name);
      if (created) {
        expect((await api.notifications.delete(created.id)).ok).toBe(true);
      }
    }
  });

  test('Apprise mode switches between API and CLI fields', async ({ page }) => {
    await loginAndGotoSettings(page, 'notifications');
    const modal = await openProvider(page, 'Apprise');

    const serverUrl = modal.locator('app-input').filter({ hasText: 'Server URL' });
    const serviceUrls = modal.locator('app-chip-input').filter({ hasText: 'Service URLs' });

    // API mode (default) shows Server URL + Config Key; CLI shows Service URLs.
    await expect(serverUrl).toBeVisible();
    await expect(serviceUrls).toHaveCount(0);

    await selectOption(modal, 'Mode', 'CLI');
    await expect(serviceUrls).toBeVisible();
    await expect(serverUrl).toHaveCount(0);
  });

  test('Pushover Emergency priority reveals retry/expire fields', async ({ page }) => {
    await loginAndGotoSettings(page, 'notifications');
    const modal = await openProvider(page, 'Pushover');

    const retry = modal.locator('app-number-input').filter({ hasText: 'Retry' });
    const expire = modal.locator('app-number-input').filter({ hasText: 'Expire' });
    await expect(retry).toHaveCount(0);
    await expect(expire).toHaveCount(0);

    await selectOption(modal, 'Priority', 'Emergency');
    await expect(retry).toBeVisible();
    await expect(expire).toBeVisible();
  });

  test('Gotify modal shows server/token fields and gates Save on required fields', async ({ page }) => {
    await loginAndGotoSettings(page, 'notifications');
    const modal = await openProvider(page, 'Gotify');

    const serverUrl = modal.locator('app-input').filter({ hasText: 'Server URL' });
    const appToken = modal.locator('app-input').filter({ hasText: 'Application Token' });
    await expect(serverUrl).toBeVisible();
    await expect(appToken).toBeVisible();

    const save = modal.getByRole('button', { name: 'Save' });
    await expect(save).toBeDisabled();

    await modal.locator('app-input').first().locator('input').fill('My Gotify'); // Name
    await serverUrl.locator('input').fill('https://gotify.example.com');
    await appToken.locator('input').fill('AzToken123');
    await expect(save).toBeEnabled();
  });

  test('Webhook modal shows URL/method/headers fields and gates Save on URL', async ({ page }) => {
    await loginAndGotoSettings(page, 'notifications');
    const modal = await openProvider(page, 'Webhook');

    const url = modal.locator('app-input').filter({ hasText: 'URL' });
    await expect(url).toBeVisible();
    await expect(modal.locator('app-select').filter({ hasText: 'Method' })).toBeVisible();
    await expect(modal.locator('app-chip-input').filter({ hasText: 'Headers' })).toBeVisible();

    const save = modal.getByRole('button', { name: 'Save' });
    await expect(save).toBeDisabled();

    await modal.locator('app-input').first().locator('input').fill('My Webhook'); // Name
    await expect(save).toBeDisabled();
    await url.locator('input').fill('https://example.com/hook');
    await expect(save).toBeEnabled();
  });

  test('Apprise modal shows the Include Images toggle', async ({ page }) => {
    await loginAndGotoSettings(page, 'notifications');
    const modal = await openProvider(page, 'Apprise');
    await expect(modal.locator('app-toggle').filter({ hasText: 'Include Images' })).toBeVisible();
  });

  test('Gotify modal hides the Include Images toggle', async ({ page }) => {
    await loginAndGotoSettings(page, 'notifications');
    const modal = await openProvider(page, 'Gotify');
    await expect(modal.locator('app-toggle').filter({ hasText: 'Enabled' })).toBeVisible();
    await expect(modal.locator('app-toggle').filter({ hasText: 'Include Images' })).toHaveCount(0);
  });

  test('Email modal shows SMTP fields and gates Save on Host, From and To', async ({ page }) => {
    await loginAndGotoSettings(page, 'notifications');
    const modal = await openProvider(page, 'Email');

    const host = modal.locator('app-input').filter({ hasText: 'Host' });
    const from = modal.locator('app-input').filter({ hasText: 'From' });
    await expect(host).toBeVisible();
    await expect(modal.locator('app-number-input').filter({ hasText: 'Port' })).toBeVisible();
    await expect(modal.locator('app-select').filter({ hasText: 'Encryption' })).toBeVisible();
    await expect(modal.locator('app-input').filter({ hasText: 'Username' })).toBeVisible();
    await expect(modal.locator('app-input').filter({ hasText: 'Password' })).toBeVisible();
    await expect(from).toBeVisible();
    await expect(modal.locator('app-chip-input').filter({ hasText: 'To' })).toBeVisible();

    const save = modal.getByRole('button', { name: 'Save' });
    await expect(save).toBeDisabled();

    await modal.locator('app-input').first().locator('input').fill('My Email'); // Name
    await host.locator('input').fill('smtp.example.com');
    await from.locator('input').fill('cleanuparr@example.com');
    await expect(save).toBeDisabled();
    await addChip(modal, 'To', 'you@example.com');
    await expect(save).toBeEnabled();
  });
});
