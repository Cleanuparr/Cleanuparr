import { test, expect } from '../fixtures/base';
import { expectKeys } from '../helpers/contract';

test.describe('QueueCleaner — config', () => {
  test('GET returns the config singleton', async ({ api }) => {
    const res = await api.queueCleaner.getConfig();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(body).toHaveProperty('enabled');
    expect(body).toHaveProperty('cronExpression');
  });

  test('GET response shape is pinned', async ({ api }) => {
    const body = await (await api.queueCleaner.getConfig()).json();
    expectKeys(body, [
      'cronExpression', 'downloadingMetadataMaxStrikes', 'enabled', 'errored', 'failedImport',
      'ignoredDownloads', 'processNoContentId', 'useAdvancedScheduling',
    ]);
  });

  test('PUT updates enabled flag and cron', async ({ api }) => {
    const before = await (await api.queueCleaner.getConfig()).json();
    const res = await api.queueCleaner.updateConfig({
      ...before,
      enabled: true,
      cronExpression: '0 0/30 * * * ?',
    });
    expect(res.ok).toBe(true);

    const after = await (await api.queueCleaner.getConfig()).json();
    expect(after.enabled).toBe(true);
    expect(after.cronExpression).toBe('0 0/30 * * * ?');

    await api.queueCleaner.updateConfig(before);
  });

  test('PUT rejects invalid cron expression', async ({ api }) => {
    const before = await (await api.queueCleaner.getConfig()).json();
    const res = await api.queueCleaner.updateConfig({
      ...before,
      cronExpression: 'not-a-cron',
    });
    expect(res.status).toBeGreaterThanOrEqual(400);
    expect(res.status).toBeLessThan(500);
  });

  test('an empty schedule is refused while enabled and kept while disabled', async ({ api }) => {
    const before = await (await api.queueCleaner.getConfig()).json();
    const enabled = {
      ...before,
      enabled: true,
      cronExpression: '0 0/30 * * * ?',
    };

    try {
      expect((await api.queueCleaner.updateConfig(enabled)).status).toBe(200);

      for (const cronExpression of ['', '   ']) {
        const refused = await api.queueCleaner.updateConfig({ ...enabled, cronExpression });
        expect(refused.status).toBe(400);
        expect(await refused.text()).toContain('Cron expression cannot be null or empty');
      }
      const kept = await (await api.queueCleaner.getConfig()).json();
      expect(kept.cronExpression).toBe('0 0/30 * * * ?');

      for (const cronExpression of ['', '   ']) {
        const disabled = await api.queueCleaner.updateConfig({ ...enabled, enabled: false, cronExpression });
        expect(disabled.status).toBe(200);
        const after = await (await api.queueCleaner.getConfig()).json();
        expect(after.enabled).toBe(false);
        expect(after.cronExpression).toBe(cronExpression);
      }
    } finally {
      expect((await api.queueCleaner.updateConfig(before)).status).toBe(200);
    }
  });

  test('GET requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.queueCleaner.getConfig();
    expect(res.status).toBe(401);
  });
});
