import { test, expect } from '@playwright/test';
import { loginAndGotoSettings, recordPosts } from '../helpers/ui';
import { CleanuparrApi } from '../helpers/api';
import { adminTokens } from '../helpers/test-lifecycle';

// Behavior-parity spec for the Arr (Sonarr) instance create/edit modal.
test.describe('Arr Settings UI', () => {
  test('required fields block saving with errors', async ({ page }) => {
    await loginAndGotoSettings(page, 'arr');
    await page.getByRole('button', { name: 'Sonarr', exact: true }).click();
    const modal = page.getByRole('dialog', { name: 'Add Sonarr Instance' });
    await expect(modal).toBeVisible();

    const createRequests = recordPosts(page, '/api/configuration/sonarr/instances');

    const nameField = modal.locator('app-input').first();
    const urlField = modal.locator('app-input').filter({ hasText: 'URL' }).first();
    const apiKeyField = modal.locator('app-input').filter({ hasText: 'API Key' });
    const save = modal.getByRole('button', { name: 'Save' });
    await expect(save).toBeEnabled();
    await expect(modal.locator('.input-error')).toHaveCount(0);

    await save.click();
    await expect(modal).toBeVisible();
    await expect(nameField.locator('.input-error')).toHaveText('Name is required');
    await expect(urlField.locator('.input-error')).toHaveText('URL is required');
    await expect(apiKeyField.locator('.input-error')).toHaveText('API key is required');
    expect(createRequests).toEqual([]);

    await nameField.locator('input').fill('E2E Sonarr'); // Name
    await urlField.locator('input').fill('http://localhost:9999');
    await expect(nameField.locator('.input-error')).toHaveCount(0);
    await expect(urlField.locator('.input-error')).toHaveCount(0);
    await expect(apiKeyField.locator('.input-error')).toHaveText('API key is required');

    await save.click();
    await expect(modal).toBeVisible();
    await expect(apiKeyField.locator('.input-error')).toHaveText('API key is required');
    expect(createRequests).toEqual([]);

    await apiKeyField.locator('input').fill('0123456789abcdef0123456789abcdef');
    await expect(apiKeyField.locator('.input-error')).toHaveCount(0);
  });

  test('create then delete an instance round-trip', async ({ page }) => {
    await loginAndGotoSettings(page, 'arr');
    await page.getByRole('button', { name: 'Sonarr', exact: true }).click();
    const modal = page.getByRole('dialog', { name: 'Add Sonarr Instance' });

    await modal.locator('app-input').first().locator('input').fill('E2E Sonarr RT');
    await modal.locator('app-input').filter({ hasText: 'URL' }).first().locator('input').fill('http://localhost:9999');
    await modal.locator('app-input').filter({ hasText: 'API Key' }).locator('input').fill('0123456789abcdef0123456789abcdef');
    await modal.getByRole('button', { name: 'Save' }).click();

    const row = page.locator('.item-row').filter({ hasText: 'E2E Sonarr RT' });
    await expect(row).toBeVisible({ timeout: 10_000 });

    await row.getByRole('button', { name: 'Delete' }).click();
    const dialog = page.getByRole('alertdialog', { name: 'Delete Instance' });
    await expect(dialog).toBeVisible();
    await dialog.getByRole('button', { name: 'Delete', exact: true }).click();
    await expect(row).toHaveCount(0, { timeout: 10_000 });
  });

  test('an unreachable instance shows the Unreachable badge', async ({ page }) => {
    const api = new CleanuparrApi({ token: adminTokens().accessToken });
    const create = await api.arr.createInstance('radarr', {
      name: 'E2E Unreachable Radarr',
      url: 'http://localhost:1',
      apiKey: 'e2e-test-key',
      version: 3,
      enabled: true,
    });
    expect(create.status).toBeLessThan(300);
    const instance = await create.json();

    try {
      await api.health.checkAll();
      await loginAndGotoSettings(page, 'arr');
      const row = page.locator('.item-row').filter({ hasText: 'E2E Unreachable Radarr' });
      await expect(row.locator('app-badge', { hasText: 'Unreachable' })).toBeVisible({ timeout: 15_000 });
    } finally {
      await api.arr.deleteInstance('radarr', instance.id);
    }
  });
});
