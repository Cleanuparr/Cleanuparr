import { spawnSync } from 'node:child_process';
import { test, expect } from '../fixtures/base';

const COMPOSE_FILE = 'docker-compose.e2e.yml';
const OLD_LOG = '/config/logs/cleanuparr-20200101.txt';
const OLD_ARCHIVE = `${OLD_LOG}.gz`;

function appShell(script: string): { status: number | null; stdout: string; stderr: string } {
  const result = spawnSync(
    'docker',
    ['compose', '-f', COMPOSE_FILE, 'exec', '-T', 'app', 'sh', '-c', script],
    { encoding: 'utf8', env: process.env },
  );
  return { status: result.status, stdout: result.stdout ?? '', stderr: result.stderr ?? '' };
}

test.describe('General: live log settings', () => {
  test('enabling archiving archives an old log on the running app', async ({ api }) => {
    const original = await api.general.getJsonConfig();
    const originalLog = original.log as Record<string, unknown>;

    try {
      // The logger deletes old files on its first write, so all limits are off before the old log exists.
      await api.general.patch({
        log: { ...originalLog, level: 'debug', archiveEnabled: false, retainedFileCount: 0, timeLimitHours: 0 },
      });
      const seeded = appShell(
        `mkdir -p /config/logs && rm -f ${OLD_LOG} ${OLD_LOG}.gz && ` +
          `printf 'old log line\\n' > ${OLD_LOG} && touch -d '2 days ago' ${OLD_LOG}`,
      );
      expect(seeded.status, seeded.stderr).toBe(0);
      await api.health.triggerCheck();

      expect(appShell(`test -f ${OLD_LOG}`).status).toBe(0);
      expect(appShell(`test -f ${OLD_ARCHIVE}`).status).not.toBe(0);

      await api.general.patch({
        log: {
          ...originalLog,
          level: 'debug',
          archiveEnabled: true,
          retainedFileCount: 1,
          timeLimitHours: 0,
          archiveRetainedCount: 60,
          archiveTimeLimitHours: 720,
        },
      });
      await api.health.triggerCheck();

      await expect
        .poll(() => appShell(`test -f ${OLD_ARCHIVE}`).status === 0, { timeout: 15_000 })
        .toBe(true);
      await expect
        .poll(() => appShell(`test -e ${OLD_LOG}`).status !== 0, { timeout: 15_000 })
        .toBe(true);
    } finally {
      const removed = appShell(`rm -f ${OLD_LOG} ${OLD_ARCHIVE}`);
      const restore = await api.general.updateConfig(original);
      expect(removed.status, removed.stderr).toBe(0);
      expect(restore.ok).toBe(true);
    }
  });
});
