import { test, expect, TEST_CONFIG, farFutureCron } from '../fixtures/base';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { buildHubConnection } from '../helpers/api/signalr';
import { adminTokens } from '../helpers/test-lifecycle';

interface JobInfo {
  jobType: string;
  status: string;
  lastRunStatus?: string | null;
  lastRunError?: string | null;
}

interface JobStats {
  completed: number;
  failed: number;
  lastRunStatus?: string | null;
  lastRunError?: string | null;
}

async function jobStats(api: import('../helpers/api').CleanuparrApi): Promise<JobStats> {
  const body = (await (await api.stats.get({ hours: 24 })).json()) as {
    jobs: { byType: Record<string, JobStats | undefined> };
  };
  return body.jobs.byType.MalwareBlocker ?? { completed: 0, failed: 0 };
}

test.describe('SignalR: failed job run', () => {
  test('stores Failed with its error and broadcasts the final JobStatusUpdate', async ({ api }) => {
    test.setTimeout(60_000);

    const original = await api.malwareBlocker.getJsonConfig();
    const originalSonarr = (original.sonarr ?? {}) as Record<string, unknown>;
    const disabled = (settings: unknown): Record<string, unknown> => ({
      ...((settings ?? {}) as Record<string, unknown>),
      enabled: false,
    });

    const client = await api.downloadClient.create(
      buildDownloadClientPayload('qbittorrent', {
        name: `failed-job-client-${Date.now()}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'admin',
      }),
    );
    expect(client.status).toBeLessThan(300);
    const clientId = (await client.json()).id as string;

    const connection = buildHubConnection({
      accessToken: adminTokens().accessToken,
      hubUrl: '/api/hubs/app',
    });
    await connection.start();

    try {
      const updated = await api.malwareBlocker.updateConfig({
        ...original,
        enabled: true,
        cronExpression: farFutureCron(),
        useAdvancedScheduling: true,
        sonarr: {
          ...originalSonarr,
          enabled: true,
          blocklistType: 'Blacklist',
          blocklistPath: `${TEST_CONFIG.mocks.notifyUrl}/missing-blocklist-${Date.now()}.txt`,
        },
        radarr: disabled(original.radarr),
        lidarr: disabled(original.lidarr),
        readarr: disabled(original.readarr),
        whisparr: disabled(original.whisparr),
        sportarr: disabled(original.sportarr),
        lazyLibrarian: disabled(original.lazyLibrarian),
        chaptarr: disabled(original.chaptarr),
      });
      expect(updated.status, await updated.clone().text()).toBe(200);

      const before = await jobStats(api);
      const updates: JobInfo[] = [];
      connection.on('JobStatusUpdate', (payload: JobInfo) => {
        if (payload.jobType === 'MalwareBlocker') {
          updates.push(payload);
        }
      });

      const trigger = await api.jobs.trigger('MalwareBlocker');
      expect(trigger.status).toBe(200);

      await expect.poll(async () => (await jobStats(api)).failed, { timeout: 30_000 }).toBe(before.failed + 1);
      // The first update is sent when the run starts and can still show an older failure.
      await expect.poll(() => updates.length, { timeout: 10_000 }).toBe(2);
      const broadcast = updates[1];
      expect(broadcast.lastRunStatus).toBe('Failed');
      expect(broadcast.lastRunError).toContain('404');

      const job = (await (await api.jobs.get('MalwareBlocker')).json()) as JobInfo;
      expect(job.lastRunStatus).toBe('Failed');
      expect(job.lastRunError).toContain('404');
      expect(broadcast.lastRunError).toBe(job.lastRunError);

      const after = await jobStats(api);
      expect(after.failed).toBe(before.failed + 1);
      expect(after.lastRunStatus).toBe('Failed');
      expect(after.lastRunError).toBe(job.lastRunError);
    } finally {
      await connection.stop();
      await api.downloadClient.delete(clientId);
      const restore = await api.malwareBlocker.updateConfig(original);
      expect(restore.ok).toBe(true);
    }
  });
});
