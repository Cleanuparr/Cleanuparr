import { randomUUID } from 'node:crypto';
import { test, expect } from '../fixtures/base';
import type { QueueRuleKind } from '../helpers/api/queue-cleaner';

function rulePayload(kind: QueueRuleKind, name: string, maxCompletionPercentage: number): Record<string, unknown> {
  const base = {
    name,
    enabled: true,
    maxStrikes: 3,
    privacyType: 'Public',
    contentType: 'All',
    minCompletionPercentage: 0,
    maxCompletionPercentage,
    deletePrivateTorrentsFromClient: false,
    changeCategory: false,
  };
  if (kind === 'stall') {
    return { ...base, resetStrikesOnProgress: true, minimumProgress: null };
  }
  return {
    ...base,
    resetStrikesOnProgress: true,
    minSpeed: '100KB',
    maxTimeHours: 0,
    ignoreAboveSize: null,
    ignoreWhileAltSpeedActive: false,
  };
}

test.describe('QueueCleaner: rule max completion validation', () => {
  test.beforeEach(async ({ api }) => {
    for (const kind of ['stall', 'slow'] as QueueRuleKind[]) {
      const rules = await (await api.queueCleaner.listRules(kind)).json();
      for (const rule of rules as Array<{ id: string }>) {
        await api.queueCleaner.deleteRule(kind, rule.id);
      }
    }
  });

  for (const kind of ['stall', 'slow'] as QueueRuleKind[]) {
    test(`${kind}: maxCompletionPercentage 0 returns 400 while 100 is accepted`, async ({ api }) => {
      const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
      const invalidName = `${kind}-zero-max-${suffix}`;
      const validName = `${kind}-full-max-${suffix}`;

      const invalid = await api.queueCleaner.createRule(kind, rulePayload(kind, invalidName, 0));
      expect(invalid.status).toBe(400);
      const rules = await (await api.queueCleaner.listRules(kind)).json();
      expect(rules.some((rule: { name: string }) => rule.name === invalidName)).toBe(false);

      const valid = await api.queueCleaner.createRule(kind, rulePayload(kind, validName, 100));
      expect(valid.status).toBeLessThan(300);
      const created: { id: string } = await valid.json();
      try {
        const listed = await (await api.queueCleaner.listRules(kind)).json();
        expect(listed.some((rule: { id: string }) => rule.id === created.id)).toBe(true);
      } finally {
        await api.queueCleaner.deleteRule(kind, created.id);
      }
    });
  }
});
