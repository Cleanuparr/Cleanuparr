import { test, expect } from '../fixtures/base';
import { getDownloadCleanerConfig, loginAndGetToken, updateDownloadCleanerConfig } from '../helpers/app-api';
import { select, toggle } from '../helpers/ui';

test.describe('General: Download Cleaner schedule', () => {
  let token: string;
  let original: Record<string, unknown>;

  test.beforeAll(async () => {
    token = await loginAndGetToken();
    const response = await getDownloadCleanerConfig(token);
    expect(response.ok).toBe(true);
    original = await response.json();
  });

  test.afterAll(async () => {
    const response = await updateDownloadCleanerConfig(token, original);
    expect(response.ok).toBe(true);
  });

  test('shows the default hourly schedule as every hour', async ({ authenticatedPage: page }) => {
    const response = await updateDownloadCleanerConfig(token, {
      enabled: false,
      cronExpression: '0 0 * * * ?',
      useAdvancedScheduling: false,
      ignoredDownloads: [],
    });
    expect(response.ok).toBe(true);

    await page.goto('/settings/download-cleaner');
    await toggle(page, 'Enabled').first().click();

    await expect(select(page, 'Schedule Unit')).toContainText('Hours');
    await expect(select(page, 'Every')).toHaveText(/^\s*1\s*$/);
  });
});
