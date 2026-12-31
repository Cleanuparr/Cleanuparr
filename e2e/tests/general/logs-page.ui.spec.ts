import { randomUUID } from 'node:crypto';
import { test, expect } from '../fixtures/base';
import { runCleanup } from '../helpers/download-cleaner';

test.describe('General: logs page', () => {
  test('shows a log line, hides it with the search filter and shows the empty state', async ({ api, authenticatedPage }, testInfo) => {
    const original = await api.general.getJsonConfig();
    const originalLog = original.log as Record<string, unknown>;
    const currentLevel = String(originalLog.level).toLowerCase();
    const targetLevel = currentLevel === 'debug' ? 'warning' : 'debug';
    const expectedMessage = `Setting global log level to ${targetLevel === 'debug' ? 'Debug' : 'Warning'}`;

    try {
      await authenticatedPage.goto('/logs');
      await expect(
        authenticatedPage.getByRole('heading', { name: 'Logs', exact: true }),
      ).toBeVisible();

      await api.general.patch({
        log: { ...originalLog, level: targetLevel },
      });

      const message = authenticatedPage
        .locator('.log-entry__message')
        .filter({ hasText: expectedMessage });
      await expect(message.first()).toBeVisible({ timeout: 15_000 });

      const search = authenticatedPage.getByRole('searchbox', { name: 'Search logs...' });
      await search.fill(`no-such-log-${Date.now()}-${randomUUID().slice(0, 8)}`);

      await expect(message).toHaveCount(0);
      await expect(
        authenticatedPage.locator('app-empty-state').filter({ hasText: 'No logs' }),
      ).toBeVisible();
    } finally {
      await runCleanup(testInfo, [() => api.general.updateConfig(original)]);
    }
  });
});
