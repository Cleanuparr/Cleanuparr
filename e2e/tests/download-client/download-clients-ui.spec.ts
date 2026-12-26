import { test, expect, Locator } from '@playwright/test';
import { loginAndGotoSettings, selectOption, recordPosts } from '../helpers/ui';

// Behavior-parity spec for the Download Clients create/edit modal (client-type driven fields).

/**
 * Matches a field by its exact label.
 *
 * Field hints mention other fields by name, so filtering on the whole field's text picks up unrelated fields as well: the API Key hint says to leave the username and password empty.
 * The match is exact because the HTTP Auth labels also contain "Username" and "Password".
 */
function field(modal: Locator, label: string): Locator {
  return modal.locator('app-input').filter({ has: modal.page().locator('label.input-label', { hasText: new RegExp(`^\\s*${label}\\s*$`) }) });
}
test.describe('Download Clients UI', () => {
  test('client type switching shows/hides fields and auto-fills URL base', async ({ page }) => {
    await loginAndGotoSettings(page, 'download-clients');
    await page.getByRole('button', { name: 'Add Client' }).click();
    const modal = page.getByRole('dialog', { name: 'Add Client' });
    await expect(modal).toBeVisible();

    const username = field(modal, 'Username');
    const urlBase = field(modal, 'URL Base').locator('input');

    // qBittorrent (default) shows Username.
    await expect(username).toBeVisible();

    // Deluge hides Username.
    await selectOption(modal, 'Client Type', 'Deluge');
    await expect(username).toHaveCount(0);

    // Transmission auto-fills the URL base.
    await selectOption(modal, 'Client Type', 'Transmission');
    await expect(urlBase).toHaveValue('transmission');
    await expect(username).toBeVisible();

    // rTorrent auto-fills a different URL base.
    await selectOption(modal, 'Client Type', 'rTorrent');
    await expect(urlBase).toHaveValue('plugins/httprpc/action.php');
  });

  test('the Flood tags toggle shows only for rTorrent', async ({ page }) => {
    await loginAndGotoSettings(page, 'download-clients');
    await page.getByRole('button', { name: 'Add Client' }).click();
    const modal = page.getByRole('dialog', { name: 'Add Client' });
    await expect(modal).toBeVisible();

    const floodTags = modal.locator('app-toggle').filter({ hasText: 'Flood tags' });

    await expect(floodTags).toHaveCount(0);

    await selectOption(modal, 'Client Type', 'rTorrent');
    await expect(floodTags).toBeVisible();

    await selectOption(modal, 'Client Type', 'qBittorrent');
    await expect(floodTags).toHaveCount(0);
  });

  test('SABnzbd shows only the API key field', async ({ page }) => {
    await loginAndGotoSettings(page, 'download-clients');
    await page.getByRole('button', { name: 'Add Client' }).click();
    const modal = page.getByRole('dialog', { name: 'Add Client' });
    await expect(modal).toBeVisible();

    await selectOption(modal, 'Client Type', 'SABnzbd');

    await expect(field(modal, 'Username')).toHaveCount(0);
    await expect(field(modal, 'Password')).toHaveCount(0);
    await expect(field(modal, 'API Key')).toBeVisible();

    const createRequests = recordPosts(page, '/api/configuration/download_client');

    const apiKeyField = field(modal, 'API Key');
    const save = modal.getByRole('button', { name: 'Save' });
    await expect(save).toBeEnabled();
    await modal.locator('app-input').first().locator('input').fill('E2E SAB Client'); // Name
    await modal.locator('app-input').filter({ hasText: 'Host' }).locator('input').fill('http://localhost:8090');
    await expect(apiKeyField.locator('.input-error')).toHaveCount(0);

    await save.click();
    await expect(modal).toBeVisible();
    await expect(apiKeyField.locator('.input-error')).toHaveText('API key is required');
    expect(createRequests).toEqual([]);

    await apiKeyField.locator('input').fill('sab-api-key');
    await expect(apiKeyField.locator('.input-error')).toHaveCount(0);
  });

  test('aMule shows only the Password field', async ({ page }) => {
    await loginAndGotoSettings(page, 'download-clients');
    await page.getByRole('button', { name: 'Add Client' }).click();
    const modal = page.getByRole('dialog', { name: 'Add Client' });
    await expect(modal).toBeVisible();

    await selectOption(modal, 'Client Type', 'aMule');

    await expect(field(modal, 'Username')).toHaveCount(0);
    await expect(field(modal, 'API Key')).toHaveCount(0);
    await expect(field(modal, 'Password')).toBeVisible();
  });

  test('name and host required block saving with errors', async ({ page }) => {
    await loginAndGotoSettings(page, 'download-clients');
    await page.getByRole('button', { name: 'Add Client' }).click();
    const modal = page.getByRole('dialog', { name: 'Add Client' });
    await expect(modal).toBeVisible();

    const createRequests = recordPosts(page, '/api/configuration/download_client');

    const nameField = modal.locator('app-input').first();
    const hostField = modal.locator('app-input').filter({ hasText: 'Host' });
    const save = modal.getByRole('button', { name: 'Save' });
    await expect(save).toBeEnabled();
    await expect(modal.locator('.input-error')).toHaveCount(0);

    await save.click();
    await expect(modal).toBeVisible();
    await expect(nameField.locator('.input-error')).toHaveText('Name is required');
    await expect(hostField.locator('.input-error')).toHaveText('Host is required');
    expect(createRequests).toEqual([]);

    await nameField.locator('input').fill('E2E Client'); // Name
    await expect(nameField.locator('.input-error')).toHaveCount(0);
    await expect(hostField.locator('.input-error')).toHaveText('Host is required');

    await save.click();
    await expect(modal).toBeVisible();
    await expect(hostField.locator('.input-error')).toHaveText('Host is required');
    expect(createRequests).toEqual([]);

    await hostField.locator('input').fill('http://localhost:8090');
    await expect(hostField.locator('.input-error')).toHaveCount(0);
  });

  test('a failed types load shows the error state and recovers on retry', async ({ page }) => {
    await page.route('**/download_client/types', (route) => route.abort());
    await loginAndGotoSettings(page, 'download-clients');

    await expect(page.getByRole('heading', { name: 'Could not connect to server' })).toBeVisible();

    await page.unroute('**/download_client/types');
    await page.getByRole('button', { name: 'Retry' }).click();

    await expect(page.getByRole('button', { name: 'Add Client' })).toBeVisible();
  });
});
