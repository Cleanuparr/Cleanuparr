import { test, expect } from '../fixtures/base';
import { expectKeys } from '../helpers/contract';

test.describe('BlacklistSync — config', () => {
  test('GET returns config singleton', async ({ api }) => {
    const res = await api.blacklistSync.getConfig();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(body).toHaveProperty('enabled');
    expect(body).toHaveProperty('cronExpression');
  });

  test('GET response shape is pinned', async ({ api }) => {
    const body = await (await api.blacklistSync.getConfig()).json();
    expectKeys(body, ['blacklistPath', 'cronExpression', 'enabled']);
  });

  test('PUT toggles enabled and stores the blacklist path without changing the schedule', async ({ api }) => {
    const before = await (await api.blacklistSync.getConfig()).json();
    const res = await api.blacklistSync.updateConfig({
      ...before,
      enabled: true,
      blacklistPath: 'https://example.com/blacklist.txt',
    });
    expect(res.ok).toBe(true);

    const after = await (await api.blacklistSync.getConfig()).json();
    expect(after.enabled).toBe(true);
    expect(after.blacklistPath).toBe('https://example.com/blacklist.txt');
    expect(after.cronExpression).toBe(before.cronExpression);

    await api.blacklistSync.updateConfig(before);
  });

  test('PUT rejects enabling without a blacklist path', async ({ api }) => {
    const before = await (await api.blacklistSync.getConfig()).json();
    const res = await api.blacklistSync.updateConfig({
      ...before,
      enabled: true,
      blacklistPath: null,
    });
    expect(res.status).toBeGreaterThanOrEqual(400);
    expect(res.status).toBeLessThan(500);
  });
});
