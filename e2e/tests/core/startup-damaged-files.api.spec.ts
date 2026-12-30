import { existsSync, rmSync, truncateSync } from 'node:fs';
import { join } from 'node:path';
import { test, expect, CleanuparrApi, TEST_CONFIG } from '../fixtures/base';
import { ensureAdminAccount } from '../helpers/api';
import { ThrowawayApp, waitForHealthy } from '../helpers/throwaway-app';

async function isHealthy(app: ThrowawayApp): Promise<boolean> {
  try {
    const response = await fetch(`${app.url}/health`);
    return response.ok;
  } catch {
    return false;
  }
}

test.describe('Startup with damaged files', () => {
  test('empty jwt-key.bin is replaced and login works again', async () => {
    const app = new ThrowawayApp();

    try {
      app.start();
      await waitForHealthy(app);

      const api = new CleanuparrApi({ baseUrl: app.url });
      await ensureAdminAccount(api);
      const firstTokens = await api.auth.loginAndCaptureTokens(
        TEST_CONFIG.adminUsername,
        TEST_CONFIG.adminPassword,
      );

      const keyPath = join(app.configPath, 'jwt-key.bin');
      expect(existsSync(keyPath)).toBe(true);

      app.stop();
      truncateSync(keyPath, 0);
      app.restart();
      await waitForHealthy(app);

      expect(app.logs()).toContain('/config/jwt-key.bin');
      expect(app.logs()).toContain('Open logins must be renewed.');

      const restartedApi = new CleanuparrApi({ baseUrl: app.url });
      const refreshed = await restartedApi.auth.refresh(firstTokens.refreshToken);
      expect(refreshed.status).toBe(200);

      const login = await restartedApi.auth.login(TEST_CONFIG.adminUsername, TEST_CONFIG.adminPassword);
      expect(login.status).toBe(200);
      const body = await login.json();
      expect(body.tokens.accessToken).toBeTruthy();
      expect(body.tokens.refreshToken).toBeTruthy();
    } finally {
      app.dispose();
    }
  });

  test('empty users.db keeps the app unhealthy and logs the file path', async () => {
    const app = new ThrowawayApp();

    try {
      app.start();
      await waitForHealthy(app);

      app.stop();
      truncateSync(join(app.configPath, 'users.db'), 0);
      app.restart();

      await expect.poll(() => app.logs(), { timeout: 30_000 }).toContain('/config/users.db');

      const logs = app.logs();
      expect(logs).toContain('Restore a backup of it, or delete it to start with a new one.');
      expect(logs).toContain('Deleting it opens the account setup again.');
      expect(await isHealthy(app)).toBe(false);
    } finally {
      app.dispose();
    }
  });

  test('deleting users.db starts healthy and opens account setup', async () => {
    const app = new ThrowawayApp();

    try {
      app.start();
      await waitForHealthy(app);

      const api = new CleanuparrApi({ baseUrl: app.url });
      await ensureAdminAccount(api);
      const before = await api.auth.status();
      expect(before.status).toBe(200);
      expect((await before.json()).setupCompleted).toBe(true);

      app.stop();
      for (const suffix of ['', '-wal', '-shm', '-journal']) {
        rmSync(join(app.configPath, `users.db${suffix}`), { force: true });
      }

      app.restart();
      await waitForHealthy(app);

      const after = await new CleanuparrApi({ baseUrl: app.url }).auth.status();
      expect(after.status).toBe(200);
      expect((await after.json()).setupCompleted).toBe(false);
    } finally {
      app.dispose();
    }
  });
});
