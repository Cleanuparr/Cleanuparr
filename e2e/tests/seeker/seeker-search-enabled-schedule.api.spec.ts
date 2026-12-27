import { test, expect } from '../fixtures/base';

interface JobInfo {
  status: string;
  schedule?: string;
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
      expect(offJob.schedule).toBe('');

      const enabled = await api.seeker.updateConfig({
        ...original,
        searchEnabled: true,
        proactiveSearchEnabled: false,
      });
      expect(enabled.status).toBe(200);

      // A run that started just before this test can still be going.
      const onJob: JobInfo = await (await api.jobs.get('Seeker')).json();
      expect(onJob.status).toMatch(/^(Scheduled|Running)$/);
      expect(onJob.schedule).toBeTruthy();
      expect(onJob.nextRunTime).toBeTruthy();
    } finally {
      const restore = await api.seeker.updateConfig(original);
      expect(restore.ok).toBe(true);
    }
  });

  test('reschedules the Seeker trigger when the interval changes while enabled', async ({ api }) => {
    const original = await (await api.seeker.getConfig()).json();

    try {
      const first = await api.seeker.updateConfig({
        ...original,
        searchEnabled: true,
        proactiveSearchEnabled: false,
        searchInterval: 120,
      });
      expect(first.status).toBe(200);

      const firstJob: JobInfo = await (await api.jobs.get('Seeker')).json();
      expect(firstJob.schedule).toBe('0 0 */2 * * ?');
      expect(firstJob.nextRunTime).toBeTruthy();

      const second = await api.seeker.updateConfig({
        ...original,
        searchEnabled: true,
        proactiveSearchEnabled: false,
        searchInterval: 360,
      });
      expect(second.status).toBe(200);

      const secondJob: JobInfo = await (await api.jobs.get('Seeker')).json();
      expect(secondJob.schedule).toBe('0 0 */6 * * ?');
      expect(secondJob.nextRunTime).toBeTruthy();

      const stored = await (await api.seeker.getConfig()).json();
      expect(stored.searchInterval).toBe(360);
    } finally {
      const restore = await api.seeker.updateConfig(original);
      expect(restore.ok).toBe(true);
    }
  });
});
