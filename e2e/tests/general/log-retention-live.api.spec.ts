import { spawnSync } from 'node:child_process';
import { test, expect } from '../fixtures/base';
import { runCleanup } from '../helpers/download-cleaner';

const COMPOSE_FILE = 'docker-compose.e2e.yml';
const OLDER_LOG = '/config/logs/cleanuparr-20200101.txt';
// Dated in the future so that no log file written during the test counts as newer.
const NEWER_LOG = '/config/logs/cleanuparr-20991231.txt';

function appShell(script: string): { status: number | null; stdout: string; stderr: string } {
  const result = spawnSync(
    'docker',
    ['compose', '-f', COMPOSE_FILE, 'exec', '-T', 'app', 'sh', '-c', script],
    { encoding: 'utf8', env: process.env },
  );
  return { status: result.status, stdout: result.stdout ?? '', stderr: result.stderr ?? '' };
}

function logExists(path: string): boolean {
  const result = appShell(`if [ -e ${path} ]; then echo present; else echo absent; fi`);
  expect(result.status, result.stderr).toBe(0);
  return result.stdout.trim() === 'present';
}

test.describe('General: live log retention', () => {
  test('retainedFileCount removes the oldest active log files on the running app', async ({ api }, testInfo) => {
    const original = await api.general.getJsonConfig();
    const originalLog = original.log as Record<string, unknown>;

    const seed = appShell(
      `mkdir -p /config/logs && rm -f ${OLDER_LOG} ${NEWER_LOG} && ` +
        `printf 'older log line\\n' > ${OLDER_LOG} && printf 'newer log line\\n' > ${NEWER_LOG}`,
    );
    expect(seed.status, seed.stderr).toBe(0);

    try {
      await api.general.patch({
        log: {
          ...originalLog,
          level: 'debug',
          archiveEnabled: false,
          retainedFileCount: 2,
          timeLimitHours: 0,
        },
      });
      await api.health.triggerCheck();

      await expect
        .poll(() => logExists(OLDER_LOG), { timeout: 15_000 })
        .toBe(false);
      expect(logExists(NEWER_LOG), 'the newer log was deleted with limit 2').toBe(true);

      await api.general.patch({
        log: {
          ...originalLog,
          level: 'debug',
          archiveEnabled: false,
          retainedFileCount: 1,
          timeLimitHours: 0,
        },
      });
      await api.health.triggerCheck();

      await expect
        .poll(() => logExists(NEWER_LOG), { timeout: 15_000 })
        .toBe(false);
    } finally {
      await runCleanup(testInfo, [
        async () => {
          const removed = appShell(`rm -f ${OLDER_LOG} ${NEWER_LOG}`);
          expect(removed.status, removed.stderr).toBe(0);
        },
        () => api.general.patch(original),
      ]);
    }
  });
});
