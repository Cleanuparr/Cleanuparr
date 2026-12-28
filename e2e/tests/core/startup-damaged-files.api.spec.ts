import { spawnSync, execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import {
  existsSync,
  mkdtempSync,
  realpathSync,
  rmSync,
  truncateSync,
} from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test, expect, CleanuparrApi, TEST_CONFIG } from '../fixtures/base';
import { ensureAdminAccount } from '../helpers/api';
import { appImage } from '../helpers/test-lifecycle';

const CONTAINER_PORT = 11011;

class ThrowawayApp {
  private readonly name = `cleanuparr-startup-${randomUUID()}`;
  private readonly configDir = realpathSync(mkdtempSync(join(tmpdir(), 'cleanuparr-startup-e2e-')));

  get url(): string {
    // Docker picks a new host port on every start.
    const mapping = execFileSync('docker', ['port', this.name, `${CONTAINER_PORT}/tcp`], {
      encoding: 'utf8',
      env: process.env,
      stdio: ['ignore', 'pipe', 'pipe'],
    })
      .trim()
      .split('\n')[0];
    const port = mapping.slice(mapping.lastIndexOf(':') + 1);
    return `http://127.0.0.1:${port}`;
  }

  get configPath(): string {
    return this.configDir;
  }

  start(): void {
    // The host user owns the mounted config folder, so run the app with the same ids.
    const uid = process.getuid?.() ?? 1000;
    const gid = process.getgid?.() ?? 1000;

    execFileSync(
      'docker',
      [
        'create',
        '--name',
        this.name,
        '--publish',
        `127.0.0.1::${CONTAINER_PORT}`,
        '--mount',
        `type=bind,source=${this.configDir},target=/config`,
        '--env',
        `PUID=${uid}`,
        '--env',
        `PGID=${gid}`,
        '--env',
        'TZ=UTC',
        appImage(),
      ],
      { encoding: 'utf8', env: process.env, stdio: ['ignore', 'pipe', 'pipe'] },
    );

    this.restart();
  }

  restart(): void {
    execFileSync('docker', ['start', this.name], {
      env: process.env,
      stdio: 'ignore',
    });
  }

  stop(): void {
    execFileSync('docker', ['stop', '--time', '10', this.name], {
      env: process.env,
      stdio: 'ignore',
    });
  }

  logs(): string {
    const result = spawnSync('docker', ['logs', this.name], {
      encoding: 'utf8',
      env: process.env,
      maxBuffer: 10 * 1024 * 1024,
    });
    return `${result.stdout ?? ''}${result.stderr ?? ''}`;
  }

  dispose(): void {
    try {
      execFileSync('docker', ['rm', '-f', this.name], {
        env: process.env,
        stdio: 'ignore',
      });
    } catch {
      // Container was never created or is already gone.
    }

    rmSync(this.configDir, { recursive: true, force: true });
  }
}

async function waitForHealthy(app: ThrowawayApp, timeoutMs = 90_000): Promise<void> {
  const deadline = Date.now() + timeoutMs;

  while (Date.now() < deadline) {
    try {
      const response = await fetch(`${app.url}/health`);
      if (response.ok) {
        return;
      }
    } catch {
      // Not listening yet.
    }

    await new Promise((resolve) => setTimeout(resolve, 500));
  }

  throw new Error(`Throwaway app did not become healthy within ${timeoutMs}ms.\n${app.logs()}`);
}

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
