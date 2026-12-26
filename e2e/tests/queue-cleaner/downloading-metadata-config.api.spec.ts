import { test, expect } from '../fixtures/base';

test.describe('QueueCleaner — downloading metadata max strikes', () => {
  test('rejects 1 and 2 and accepts 0', async ({ api }) => {
    const before = await api.queueCleaner.getConfig().then((res) => res.json());

    try {
      for (const invalid of [1, 2]) {
        const res = await api.queueCleaner.updateConfig({ ...before, downloadingMetadataMaxStrikes: invalid });
        expect(res.status, `downloadingMetadataMaxStrikes ${invalid}`).toBe(400);

        const current = await api.queueCleaner.getConfig().then((r) => r.json());
        expect(current.downloadingMetadataMaxStrikes).toBe(before.downloadingMetadataMaxStrikes);
      }

      const accepted = await api.queueCleaner.updateConfig({ ...before, downloadingMetadataMaxStrikes: 0 });
      expect(accepted.status).toBe(200);
      const saved = await api.queueCleaner.getConfig().then((r) => r.json());
      expect(saved.downloadingMetadataMaxStrikes).toBe(0);
    } finally {
      const restore = await api.queueCleaner.updateConfig(before);
      expect(restore.ok).toBe(true);
    }
  });
});
