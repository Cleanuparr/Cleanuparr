import { test, expect } from '../fixtures/base';

test.describe('QueueCleaner: ignored downloads persistence', () => {
  test('ignored downloads survive a config save', async ({ api }) => {
    const baseline = await api.queueCleaner.getJsonConfig();
    const ignored = [`ignored-hash-${Date.now()}`, 'ignored-category'];

    try {
      const update = await api.queueCleaner.updateConfig({ ...baseline, ignoredDownloads: ignored });
      expect(update.status).toBe(200);

      const saved = await api.queueCleaner.getJsonConfig();
      expect(saved.ignoredDownloads).toEqual(ignored);
    } finally {
      const restore = await api.queueCleaner.updateConfig(baseline);
      expect(restore.ok).toBe(true);
    }
  });
});
