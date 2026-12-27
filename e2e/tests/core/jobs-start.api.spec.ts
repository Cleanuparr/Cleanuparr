import { test, expect } from '../fixtures/base';

interface JobBody {
  status: string;
  schedule: string;
  nextRunTime?: string;
}

test.describe('Core: start job', () => {
  test('POST /api/jobs/QueueCleaner/start schedules the job with the requested interval', async ({ api }) => {
    const original = await api.queueCleaner.getJsonConfig();
    try {
      const start = await api.jobs.start('QueueCleaner', { every: 30, type: 'Minutes' });
      expect(start.status).toBe(200);
      const body: { message: string } = await start.json();
      expect(body.message).toContain('QueueCleaner');

      const jobRes = await api.jobs.get('QueueCleaner');
      expect(jobRes.status).toBe(200);
      const job: JobBody = await jobRes.json();
      expect(job.status).toBe('Scheduled');
      expect(job.schedule).toContain('0/30');
      expect(job.nextRunTime).toBeTruthy();
    } finally {
      await api.queueCleaner.updateConfig(original);
    }
  });

  test('POST start rejects an invalid schedule, a missing schedule and the Seeker job', async ({ api }) => {
    const original = await api.queueCleaner.getJsonConfig();
    try {
      const invalid = await api.jobs.start('QueueCleaner', { every: 7, type: 'Minutes' });
      expect(invalid.status).toBe(400);
      expect((await invalid.json()).detail).toContain("Failed to start job 'QueueCleaner'");

      const missing = await api.client.post('/api/jobs/QueueCleaner/start', {});
      expect(missing.status).toBe(400);
      expect(Object.keys((await missing.json()).errors)).toContain('Schedule');

      const seeker = await api.jobs.start('Seeker', { every: 30, type: 'Minutes' });
      expect(seeker.status).toBe(400);
      expect((await seeker.json()).detail).toBe('The Seeker job cannot be manually controlled');
    } finally {
      await api.queueCleaner.updateConfig(original);
    }
  });
});
