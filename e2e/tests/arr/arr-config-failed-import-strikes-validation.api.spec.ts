import { test, expect } from '../fixtures/base';

test.describe('Arr config: failedImportMaxStrikes validation', () => {
  test('rejects -2, 1 and 2 and accepts a value of 3 or more', async ({ api }) => {
    const initial = await (await api.arr.getConfig('sonarr')).json();
    const original: number = initial.failedImportMaxStrikes;
    const validValue = original === 3 ? 4 : 3;

    try {
      for (const invalid of [-2, 1, 2]) {
        const update = await api.arr.updateConfig('sonarr', { failedImportMaxStrikes: invalid });
        expect(update.status, `failedImportMaxStrikes ${invalid}`).toBe(400);

        const current = await (await api.arr.getConfig('sonarr')).json();
        expect(current.failedImportMaxStrikes, `failedImportMaxStrikes ${invalid} must not persist`).toBe(original);
      }

      const accepted = await api.arr.updateConfig('sonarr', { failedImportMaxStrikes: validValue });
      expect(accepted.status).toBe(200);
      const saved = await (await api.arr.getConfig('sonarr')).json();
      expect(saved.failedImportMaxStrikes).toBe(validValue);
    } finally {
      const restore = await api.arr.updateConfig('sonarr', { failedImportMaxStrikes: original });
      expect(restore.ok).toBe(true);
    }
  });
});
