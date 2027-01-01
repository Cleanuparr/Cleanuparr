import { test, expect } from '../fixtures/base';

test.describe.serial('DownloadCleaner — config', () => {
  test('returns default config with clients + ignored downloads', async ({ api }) => {
    const res = await api.downloadCleaner.getConfig();
    expect(res.status).toBe(200);

    const body = await res.json();
    expect(body).toHaveProperty('enabled');
    expect(body).toHaveProperty('cronExpression');
    expect(body).toHaveProperty('useAdvancedScheduling');
    expect(body).toHaveProperty('ignoredDownloads');
    expect(body).toHaveProperty('clients');
    expect(Array.isArray(body.clients)).toBe(true);
  });

  test('updates global download cleaner config', async ({ api }) => {
    const current = await (await api.downloadCleaner.getConfig()).json();

    const updateRes = await api.downloadCleaner.updateConfig({
      enabled: !current.enabled,
      cronExpression: current.cronExpression,
      useAdvancedScheduling: current.useAdvancedScheduling,
      ignoredDownloads: current.ignoredDownloads,
    });
    expect(updateRes.status).toBe(200);

    const updated = await (await api.downloadCleaner.getConfig()).json();
    expect(updated.enabled).toBe(!current.enabled);

    await api.downloadCleaner.updateConfig({
      enabled: current.enabled,
      cronExpression: current.cronExpression,
      useAdvancedScheduling: current.useAdvancedScheduling,
      ignoredDownloads: current.ignoredDownloads,
    });
  });

  test('updates ignored downloads list', async ({ api }) => {
    const current = await (await api.downloadCleaner.getConfig()).json();

    const updateRes = await api.downloadCleaner.updateConfig({
      enabled: current.enabled,
      cronExpression: current.cronExpression,
      useAdvancedScheduling: current.useAdvancedScheduling,
      ignoredDownloads: ['test-ignored-hash-123'],
    });
    expect(updateRes.status).toBe(200);

    const updated = await (await api.downloadCleaner.getConfig()).json();
    expect(updated.ignoredDownloads).toContain('test-ignored-hash-123');

    await api.downloadCleaner.updateConfig({
      enabled: current.enabled,
      cronExpression: current.cronExpression,
      useAdvancedScheduling: current.useAdvancedScheduling,
      ignoredDownloads: current.ignoredDownloads,
    });
  });

  test('rejects invalid cron expression', async ({ api }) => {
    const current = await (await api.downloadCleaner.getConfig()).json();
    const res = await api.downloadCleaner.updateConfig({
      enabled: current.enabled,
      cronExpression: 'not-a-valid-cron',
      useAdvancedScheduling: true,
      ignoredDownloads: current.ignoredDownloads,
    });
    expect(res.status).toBeGreaterThanOrEqual(400);
  });

  test('an empty schedule is refused while enabled and kept while disabled', async ({ api }) => {
    const before = await (await api.downloadCleaner.getConfig()).json();
    const enabled = {
      ...before,
      enabled: true,
      cronExpression: '0 0/30 * * * ?',
    };

    try {
      expect((await api.downloadCleaner.updateConfig(enabled)).status).toBe(200);

      for (const cronExpression of ['', '   ']) {
        const refused = await api.downloadCleaner.updateConfig({ ...enabled, cronExpression });
        expect(refused.status).toBe(400);
        expect(await refused.text()).toContain('Cron expression cannot be null or empty');
      }
      const kept = await (await api.downloadCleaner.getConfig()).json();
      expect(kept.cronExpression).toBe('0 0/30 * * * ?');

      for (const cronExpression of ['', '   ']) {
        const disabled = await api.downloadCleaner.updateConfig({ ...enabled, enabled: false, cronExpression });
        expect(disabled.status).toBe(200);
        const after = await (await api.downloadCleaner.getConfig()).json();
        expect(after.enabled).toBe(false);
        expect(after.cronExpression).toBe(cronExpression);
      }
    } finally {
      expect((await api.downloadCleaner.updateConfig(before)).status).toBe(200);
    }
  });

  test('GET requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.downloadCleaner.getConfig();
    expect(res.status).toBe(401);
  });
});
