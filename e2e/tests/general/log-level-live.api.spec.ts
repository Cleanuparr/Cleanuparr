import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { appLogsSince } from '../helpers/test-lifecycle';

test.describe('General: live log level', () => {
  test('changing the log level applies without a restart', async ({ api, anonymousApi }) => {
    const original = await api.general.getJsonConfig();
    const originalLog = original.log as Record<string, unknown>;

    try {
      const warningStart = new Date().toISOString();
      await api.general.patch({ log: { ...originalLog, level: 'warning' } });

      const login = await anonymousApi.auth.login(
        TEST_CONFIG.adminUsername,
        TEST_CONFIG.adminPassword,
      );
      expect(login.status).toBe(200);

      await api.general.patch({ log: { ...originalLog, level: 'debug' } });

      await expect
        .poll(() => appLogsSince(warningStart), { timeout: 15_000 })
        .toContain('Setting global log level to Debug');

      const warningWindow = appLogsSince(warningStart);
      expect(warningWindow).toContain('Setting global log level to Warning');
      expect(warningWindow).not.toContain('logged in (2FA disabled)');

      const debugStart = new Date().toISOString();
      const check = await api.health.triggerCheck();
      expect(check.status).toBe(200);
      await api.general.updateConfig(original);

      await expect
        .poll(() => appLogsSince(debugStart), { timeout: 15_000 })
        .toContain('Checking health for all enabled clients');
    } finally {
      await api.general.updateConfig(original).catch(() => undefined);
    }
  });
});
