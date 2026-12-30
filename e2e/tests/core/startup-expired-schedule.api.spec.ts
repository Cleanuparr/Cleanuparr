import { join } from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import { test, expect, CleanuparrApi, TEST_CONFIG } from '../fixtures/base';
import { ensureAdminAccount } from '../helpers/api';
import { ThrowawayApp, waitForHealthy } from '../helpers/throwaway-app';

const EXPIRED_CRON = '0 0 * * * ? 2020';
const VALID_CRON = '0 0/5 * * * ?';

function setSchedule(db: DatabaseSync, table: string, cron: string): void {
  const result = db.prepare(`UPDATE ${table} SET enabled = 1, cron_expression = ?`).run(cron);
  expect(Number(result.changes)).toBe(1);
}

async function jobStatus(api: CleanuparrApi, job: string): Promise<string> {
  const response = await api.jobs.get(job);
  expect(response.status).toBe(200);
  return (await response.json()).status;
}

test.describe('Startup with an expired schedule', () => {
  test('one expired schedule leaves the other jobs running', async () => {
    const app = new ThrowawayApp();

    try {
      app.start();
      await waitForHealthy(app);
      await ensureAdminAccount(new CleanuparrApi({ baseUrl: app.url }));

      app.stop();
      const db = new DatabaseSync(join(app.configPath, 'cleanuparr.db'));
      try {
        setSchedule(db, 'queue_cleaner_configs', EXPIRED_CRON);
        setSchedule(db, 'download_cleaner_configs', VALID_CRON);
      } finally {
        db.close();
      }

      app.restart();
      await waitForHealthy(app);

      const { accessToken } = await new CleanuparrApi({ baseUrl: app.url }).auth.loginAndCaptureTokens(
        TEST_CONFIG.adminUsername,
        TEST_CONFIG.adminPassword,
      );
      const api = new CleanuparrApi({ baseUrl: app.url, token: accessToken });

      await expect.poll(() => jobStatus(api, 'DownloadCleaner'), { timeout: 30_000 }).toBe('Scheduled');
      expect(await jobStatus(api, 'QueueCleaner')).toBe('Not Scheduled');
      expect(app.logs()).toContain('Failed to register job QueueCleaner');
      expect(app.logs()).toContain(`Could not compute fire times for cron expression: ${EXPIRED_CRON}`);
    } finally {
      app.dispose();
    }
  });
});
