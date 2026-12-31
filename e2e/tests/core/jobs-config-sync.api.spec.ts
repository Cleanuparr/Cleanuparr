import { rmSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { test, expect, CleanuparrApi } from '../fixtures/base';
import { writeFileShared } from '../helpers/shared-volume';
import { runCleanup } from '../helpers/download-cleaner';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const BLACKLIST_FILE = join(HOST_DOWNLOADS, 'jobs-blacklist-sync-e2e.txt');
const APP_BLACKLIST_PATH = '/e2e-downloads/jobs-blacklist-sync-e2e.txt';
const CRON_FIRST = '0 0 */6 * * ?';
const CRON_SECOND = '30 0 */6 * * ?';

interface JobBody {
  jobType?: string;
  name?: string;
  status: string;
  schedule?: string;
  nextRunTime?: string | null;
}

async function getJob(api: CleanuparrApi, jobType: string): Promise<JobBody> {
  const res = await api.jobs.list();
  expect(res.status, 'GET /api/jobs failed').toBe(200);
  const body = await res.json();
  const jobs: JobBody[] = Array.isArray(body) ? body : body.jobs ?? body.items ?? [];
  const found = jobs.find((job) => (job.jobType ?? job.name) === jobType);
  if (!found) {
    throw new Error(`job ${jobType} missing from GET /api/jobs`);
  }
  return found;
}

async function expectStopped(api: CleanuparrApi, jobType: string): Promise<void> {
  const job = await getJob(api, jobType);
  expect(job.status, `${jobType} should have no trigger while disabled`).toBe('Not Scheduled');
  expect(job.schedule ?? '', `${jobType} should report no schedule while disabled`).toBe('');
  expect(job.nextRunTime ?? null, `${jobType} should have no next run while disabled`).toBeNull();
}

async function expectScheduled(api: CleanuparrApi, jobType: string, cron: string): Promise<JobBody> {
  const job = await getJob(api, jobType);
  expect(job.status, `${jobType} should be scheduled while enabled`).toMatch(/^(Scheduled|Running)$/);
  expect(job.schedule, `${jobType} schedule`).toBe(cron);
  expect(job.nextRunTime, `${jobType} next run`).toBeTruthy();
  return job;
}

async function expectOk(request: Promise<Response>, action: string): Promise<void> {
  const res = await request;
  expect(res.status, `${action}: ${await res.text()}`).toBe(200);
}

test.describe.serial('Job schedules follow their configuration', () => {
  test('Queue Cleaner: disabling stops the job, enabling and a new cron reschedule it', async ({ api }, testInfo) => {
    const original = await api.queueCleaner.getJsonConfig();
    const base = { ...original, useAdvancedScheduling: true, ignoredDownloads: [] };

    try {
      await expectOk(api.queueCleaner.updateConfig({ ...base, enabled: false, cronExpression: CRON_FIRST }), 'disable QueueCleaner');
      await expectStopped(api, 'QueueCleaner');

      await expectOk(api.queueCleaner.updateConfig({ ...base, enabled: true, cronExpression: CRON_FIRST }), 'enable QueueCleaner');
      const first = await expectScheduled(api, 'QueueCleaner', CRON_FIRST);

      await expectOk(api.queueCleaner.updateConfig({ ...base, enabled: true, cronExpression: CRON_SECOND }), 'reschedule QueueCleaner');
      const second = await expectScheduled(api, 'QueueCleaner', CRON_SECOND);
      expect(second.nextRunTime, 'a new cron expression should move the next run').not.toBe(first.nextRunTime);
    } finally {
      await runCleanup(testInfo, [
        () => expectOk(api.queueCleaner.updateConfig(original), 'restore QueueCleaner'),
      ]);
    }
  });

  test('Malware Blocker: disabling stops the job, enabling and a new cron reschedule it', async ({ api }, testInfo) => {
    const original = await api.malwareBlocker.getJsonConfig();
    const sonarr = {
      ...(original.sonarr as Record<string, unknown>),
      enabled: true,
      blocklistType: 'Blacklist',
      blocklistPath: 'https://example.com/blocklist.txt',
    };
    const base = { ...original, sonarr, useAdvancedScheduling: true };

    try {
      await expectOk(api.malwareBlocker.updateConfig({ ...base, enabled: false, cronExpression: CRON_FIRST }), 'disable MalwareBlocker');
      await expectStopped(api, 'MalwareBlocker');

      await expectOk(api.malwareBlocker.updateConfig({ ...base, enabled: true, cronExpression: CRON_FIRST }), 'enable MalwareBlocker');
      const first = await expectScheduled(api, 'MalwareBlocker', CRON_FIRST);

      await expectOk(api.malwareBlocker.updateConfig({ ...base, enabled: true, cronExpression: CRON_SECOND }), 'reschedule MalwareBlocker');
      const second = await expectScheduled(api, 'MalwareBlocker', CRON_SECOND);
      expect(second.nextRunTime, 'a new cron expression should move the next run').not.toBe(first.nextRunTime);
    } finally {
      await runCleanup(testInfo, [
        () => expectOk(api.malwareBlocker.updateConfig(original), 'restore MalwareBlocker'),
      ]);
    }
  });

  test('Download Cleaner: disabling stops the job, enabling and a new cron reschedule it', async ({ api }, testInfo) => {
    const original = await (await api.downloadCleaner.getConfig()).json();
    const payload = (enabled: boolean, cronExpression: string) => ({
      enabled,
      cronExpression,
      useAdvancedScheduling: true,
      ignoredDownloads: (original.ignoredDownloads as string[] | undefined) ?? [],
    });

    try {
      await expectOk(api.downloadCleaner.updateConfig(payload(false, CRON_FIRST)), 'disable DownloadCleaner');
      await expectStopped(api, 'DownloadCleaner');

      await expectOk(api.downloadCleaner.updateConfig(payload(true, CRON_FIRST)), 'enable DownloadCleaner');
      const first = await expectScheduled(api, 'DownloadCleaner', CRON_FIRST);

      await expectOk(api.downloadCleaner.updateConfig(payload(true, CRON_SECOND)), 'reschedule DownloadCleaner');
      const second = await expectScheduled(api, 'DownloadCleaner', CRON_SECOND);
      expect(second.nextRunTime, 'a new cron expression should move the next run').not.toBe(first.nextRunTime);
    } finally {
      await runCleanup(testInfo, [
        () => expectOk(
          api.downloadCleaner.updateConfig({
            enabled: original.enabled as boolean,
            cronExpression: original.cronExpression as string,
            useAdvancedScheduling: original.useAdvancedScheduling as boolean,
            ignoredDownloads: (original.ignoredDownloads as string[] | undefined) ?? [],
          }),
          'restore DownloadCleaner',
        ),
      ]);
    }
  });

  test('Blacklist Sync: disabling stops the job and enabling starts it', async ({ api }, testInfo) => {
    const original = await (await api.blacklistSync.getConfig()).json();
    writeFileShared(BLACKLIST_FILE, '*.exe\n');

    try {
      await expectOk(
        api.blacklistSync.updateConfig({ enabled: false, blacklistPath: original.blacklistPath ?? null }),
        'disable BlacklistSynchronizer',
      );
      await expectStopped(api, 'BlacklistSynchronizer');

      await expectOk(
        api.blacklistSync.updateConfig({ enabled: true, blacklistPath: APP_BLACKLIST_PATH }),
        'enable BlacklistSynchronizer',
      );
      await expect.poll(async () => {
        const job = await getJob(api, 'BlacklistSynchronizer');
        return { status: job.status, schedule: job.schedule ?? '' };
      }, { message: 'BlacklistSynchronizer never showed its cron trigger', timeout: 30_000, intervals: [500] })
        .toEqual({ status: 'Scheduled', schedule: original.cronExpression });
      await expectScheduled(api, 'BlacklistSynchronizer', original.cronExpression as string);
    } finally {
      await runCleanup(testInfo, [
        () => expectOk(
          api.blacklistSync.updateConfig({
            enabled: original.enabled as boolean,
            blacklistPath: (original.blacklistPath as string | null) ?? null,
          }),
          'restore BlacklistSynchronizer',
        ),
        async () => {
          rmSync(BLACKLIST_FILE, { force: true });
        },
      ]);
    }
  });
});
