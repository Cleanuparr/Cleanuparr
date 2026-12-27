import { test, expect } from '../fixtures/base';
import { loginAndGetToken } from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';
import { appLogsSince } from '../helpers/test-lifecycle';

interface DownloadCleanerStats {
  completed: number;
  failed: number;
  lastRunStatus?: string | null;
}

interface StatsBody {
  jobs: { byType: Record<string, DownloadCleanerStats | undefined> };
}

async function statsOf(api: CleanuparrApi): Promise<DownloadCleanerStats> {
  const res = await api.stats.get({ hours: 24 });
  expect(res.status).toBe(200);
  const body: StatsBody = await res.json();
  return body.jobs.byType.DownloadCleaner ?? { completed: 0, failed: 0 };
}

test.describe('Download Cleaner: no enabled client', () => {
  test('finishes as completed without a failed run', async ({ api }) => {
    const list: { clients?: Array<{ id: string }> } = await (await api.downloadClient.list()).json();
    for (const client of list.clients ?? []) {
      await api.downloadClient.delete(client.id);
    }

    const token = await loginAndGetToken();
    const admin = new CleanuparrApi({ token });
    const before = await statsOf(admin);
    const startedAt = new Date().toISOString();

    const trigger = await admin.jobs.trigger('DownloadCleaner');
    expect(trigger.status).toBe(200);

    await expect
      .poll(
        async () => {
          const stats = await statsOf(admin);
          return stats.completed + stats.failed;
        },
        { timeout: 20_000, intervals: [500] },
      )
      .toBeGreaterThan(before.completed + before.failed);

    const after = await statsOf(admin);
    expect(after.completed).toBe(before.completed + 1);
    expect(after.failed).toBe(before.failed);
    expect(after.lastRunStatus).toBe('Completed');

    const job: { lastRunStatus?: string | null } = await (await admin.jobs.get('DownloadCleaner')).json();
    expect(job.lastRunStatus).toBe('Completed');

    await expect
      .poll(() => appLogsSince(startedAt), { timeout: 10_000 })
      .toContain('Processing skipped because no download clients are configured');
  });
});
