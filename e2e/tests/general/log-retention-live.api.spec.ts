import { spawnSync } from 'node:child_process';
import { test, expect } from '../fixtures/base';
import { runCleanup } from '../helpers/download-cleaner';

const COMPOSE_FILE = 'docker-compose.e2e.yml';
const OLDER_LOG = '/config/logs/cleanuparr-20200101.txt';
const NEWER_LOG = '/config/logs/cleanuparr-20200102.txt';

function appShell(script: string): { status: number | null; stdout: string; stderr: string } {
  const result = spawnSync(
    'docker',
    ['compose', '-f', COMPOSE_FILE, 'exec', '-T', 'app', 'sh', '-c', script],
    { encoding: 'utf8', env: process.env },
  );
  return { status: result.status, stdout: result.stdout ?? '', stderr: result.stderr ?? '' };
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
        .poll(() => appShell(`test -e ${OLDER_LOG}`).status !== 0, { timeout: 15_000 })
        .toBe(true);
      expect(appShell(`test -e ${NEWER_LOG}`).status, 'the newer old log was deleted with limit 2').toBe(0);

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
        .poll(() => appShell(`test -e ${NEWER_LOG}`).status !== 0, { timeout: 15_000 })
        .toBe(true);
    } finally {
      await runCleanup(testInfo, [
        async () => {
          appShell(`rm -f ${OLDER_LOG} ${NEWER_LOG}`);
        },
        () => api.general.updateConfig(original),
      ]);
    }
  });
});
