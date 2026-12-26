import { test, expect } from '../fixtures/base';

interface JobInfo {
  status: string;
  schedule?: string | null;
  nextRunTime?: string | null;
}

test.describe('Seeker: searchEnabled controls the job schedule', () => {
  test('has no next run while search is off and gets one when enabled', async ({ api }) => {
    const original = await (await api.seeker.getConfig()).json();

    try {
      const disabled = await api.seeker.updateConfig({
        ...original,
        searchEnabled: false,
        proactiveSearchEnabled: false,
      });
      expect(disabled.status).toBe(200);

      const offJob: JobInfo = await (await api.jobs.get('Seeker')).json();
      expect(offJob.status).toBe('Not Scheduled');
      expect(offJob.nextRunTime ?? null).toBeNull();
      expect(offJob.schedule ?? null).toBeNull();

      const enabled = await api.seeker.updateConfig({
        ...original,
        searchEnabled: true,
        proactiveSearchEnabled: false,
      });
      expect(enabled.status).toBe(200);

      await expect
        .poll(
          async () => {
            const job: JobInfo = await (await api.jobs.get('Seeker')).json();
            return job.status === 'Scheduled' && Boolean(job.nextRunTime);
          },
          { timeout: 10_000 },
        )
        .toBe(true);
    } finally {
      const restore = await api.seeker.updateConfig(original);
      expect(restore.ok).toBe(true);
    }
  });
});
