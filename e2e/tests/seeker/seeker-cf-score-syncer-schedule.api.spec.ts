import { test, expect, TEST_CONFIG } from '../fixtures/base';
import type { CleanuparrApi } from '../helpers/api';
import { ArrStubs } from '../helpers/mocks';

interface SeekerConfig {
  proactiveSearchEnabled: boolean;
  instances: Array<{ arrInstanceId: string; enabled: boolean; useCustomFormatScore: boolean }>;
}

interface JobInfo {
  status: string;
  nextRunTime?: string | null;
}

async function applySettings(
  api: CleanuparrApi,
  instanceId: string,
  proactiveSearchEnabled: boolean,
  useCustomFormatScore: boolean,
): Promise<void> {
  const current = await (await api.seeker.getConfig()).json();
  const instances = current.instances.map((instance: { arrInstanceId: string }) =>
    instance.arrInstanceId === instanceId
      ? { ...instance, enabled: true, useCustomFormatScore }
      : instance,
  );

  const update = await api.seeker.updateConfig({
    ...current,
    proactiveSearchEnabled,
    instances,
  });
  expect(update.ok, `seeker config update: ${update.status} ${await update.text()}`).toBe(true);
}

async function syncerStatus(api: CleanuparrApi): Promise<JobInfo> {
  return (await api.jobs.get('CustomFormatScoreSyncer')).json();
}

test.describe('Seeker: custom format score syncer schedule', () => {
  test('is scheduled only with proactive search and an instance using custom format scores', async ({ api, mocks }) => {
    await ArrStubs.applyArrDefaults(mocks.arr);
    await mocks.arr.stub(ArrStubs.arrQualityProfilesStub());
    await mocks.arr.stub(ArrStubs.arrMoviesStub([]));

    const baseline = await (await api.seeker.getConfig()).json();
    const created = await api.arr.createInstance('radarr', {
      name: `cf-syncer-${Date.now()}`,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'cf-syncer-key',
      version: 5,
      enabled: true,
    });
    expect(created.status).toBeLessThan(300);
    const instance: { id: string } = await created.json();

    try {
      await applySettings(api, instance.id, false, true);
      expect((await syncerStatus(api)).status).toBe('Not Scheduled');

      await applySettings(api, instance.id, true, false);
      expect((await syncerStatus(api)).status).toBe('Not Scheduled');

      await applySettings(api, instance.id, true, true);
      await expect
        .poll(
          async () => {
            const job = await syncerStatus(api);
            return job.status === 'Scheduled' && Boolean(job.nextRunTime);
          },
          { timeout: 10_000 },
        )
        .toBe(true);

      await applySettings(api, instance.id, false, true);
      await expect.poll(async () => (await syncerStatus(api)).status, { timeout: 10_000 }).toBe('Not Scheduled');
    } finally {
      await api.arr.deleteInstance('radarr', instance.id);
      const restore = await api.seeker.updateConfig(baseline);
      expect(restore.ok).toBe(true);
    }
  });
});
