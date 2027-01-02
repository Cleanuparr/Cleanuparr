import { test, expect } from '../fixtures/base';
import type { CleanuparrApi } from '../helpers/api';

const TRIGGERABLE = ['QueueCleaner', 'MalwareBlocker', 'DownloadCleaner', 'BlacklistSynchronizer'] as const;

interface JobBody {
  jobType?: string;
  status: string;
  schedule?: string;
  lastRunStatus?: string | null;
  lastRunError?: string | null;
}

async function finishedRuns(api: CleanuparrApi, jobType: string): Promise<number> {
  const body = (await (await api.stats.get({ hours: 24 })).json()) as {
    jobs?: { byType?: Record<string, { completed?: number; failed?: number } | undefined> };
  };
  const runs = body.jobs?.byType?.[jobType];
  return (runs?.completed ?? 0) + (runs?.failed ?? 0);
}

test.describe('Core — jobs', () => {
  test('GET /api/jobs returns array of job statuses', async ({ api }) => {
    const res = await api.jobs.list();
    expect(res.status).toBe(200);
    const body = await res.json();
    const jobs = Array.isArray(body) ? body : body.jobs ?? body.items ?? [];
    expect(Array.isArray(jobs)).toBe(true);
    expect(jobs.length).toBeGreaterThan(0);
  });

  test('GET /api/jobs/{type} returns single job info', async ({ api }) => {
    const res = await api.jobs.get('QueueCleaner');
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(body).toHaveProperty('jobType');
  });

  for (const type of TRIGGERABLE) {
    test(`POST /trigger ${type} runs the job once and records its outcome`, async ({ api }) => {
      const originalConfig =
        type === 'BlacklistSynchronizer' ? await (await api.blacklistSync.getConfig()).json() : undefined;
      if (type === 'BlacklistSynchronizer') {
        const updated = await api.blacklistSync.updateConfig({ enabled: false, blacklistPath: null });
        expect(updated.ok).toBe(true);
      }

      try {
        const before = await finishedRuns(api, type);

        const res = await api.jobs.trigger(type);
        expect(res.status).toBe(200);
        const body = await res.json();
        expect(body.message).toContain(type);

        await expect
          .poll(() => finishedRuns(api, type), { timeout: 30_000, intervals: [500] })
          .toBeGreaterThan(before);

        const job: JobBody = await (await api.jobs.get(type)).json();
        if (type === 'BlacklistSynchronizer') {
          expect(job.lastRunStatus).toBe('Failed');
          expect(job.lastRunError).toBe('Blacklist sync path is not configured');
        } else {
          expect(job.lastRunStatus).toBe('Completed');
          expect(job.lastRunError ?? null).toBeNull();
        }
      } finally {
        if (originalConfig) {
          expect((await api.blacklistSync.updateConfig(originalConfig)).ok).toBe(true);
        }
      }
    });
  }

  test('POST /trigger rejects the Seeker and unknown job names', async ({ api }) => {
    const seeker = await api.jobs.trigger('Seeker');
    expect(seeker.status).toBe(400);
    expect((await seeker.json()).detail).toBe('The Seeker job cannot be manually triggered');

    const unknown = await api.jobs.trigger('NotAJob');
    expect(unknown.status).toBe(400);
  });

  test('PUT /schedule rejects an invalid interval and leaves the schedule unchanged', async ({ api }) => {
    const before: JobBody = await (await api.jobs.get('QueueCleaner')).json();

    const res = await api.jobs.updateSchedule('QueueCleaner', { every: 7, type: 'Minutes' });
    expect(res.status).toBe(400);
    expect((await res.json()).detail).toContain('Invalid value for Minutes: 7');

    const after: JobBody = await (await api.jobs.get('QueueCleaner')).json();
    expect(after.schedule).toBe(before.schedule);
    expect(after.status).toBe(before.status);
  });

  test('PUT /schedule accepts valid interval', async ({ api }) => {
    const res = await api.jobs.updateSchedule('QueueCleaner', { every: 30, type: 'Minutes' });
    expect(res.ok).toBe(true);
  });

  test('GET requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.jobs.list();
    expect(res.status).toBe(401);
  });
});
