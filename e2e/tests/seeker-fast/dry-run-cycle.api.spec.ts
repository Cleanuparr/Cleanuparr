import { test, expect } from '../fixtures/base';
import type { CleanuparrApi } from '../helpers/api';
import {
  arrangeSearchableInstance,
  teardownSearchableInstances,
  triggerSeekerAndWait,
  waitForSearchEvent,
} from '../helpers/seeker-fast';
import { listSearchEvents } from '../helpers/seeker-live';

interface InstanceStat {
  instanceId: string;
  itemsTracked: number;
  totalSearchCount: number;
  currentCycleId: string | null;
  cycleItemsSearched: number;
  cycleItemsTotal: number;
  cycleItemsRemaining: number;
  cycleStartedAt: string | null;
  cycleCompletedAt: string | null;
  lastCycleStartedAt: string | null;
  lastCycleCompletedAt: string | null;
}

async function instanceStat(api: CleanuparrApi, instanceId: string): Promise<InstanceStat | undefined> {
  const body = (await (await api.seeker.getSearchStatsSummary()).json()) as {
    perInstanceStats: InstanceStat[];
  };
  return body.perInstanceStats.find((stat) => stat.instanceId === instanceId);
}

test.describe('Seeker: dry-run cycles and reset', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('shows the dry-run cycle and resets only it, leaving the live cycle intact', async ({ api, mocks }) => {
    test.setTimeout(120_000);

    const title = 'Dry Run Cycle Item';
    const instanceId = await arrangeSearchableInstance(api, mocks, title, [], { minCycleTimeDays: 7 });
    const originalGeneral = await api.general.getJsonConfig();

    try {
      await triggerSeekerAndWait(api);
      await waitForSearchEvent(api, instanceId, title);

      const live = await instanceStat(api, instanceId);
      expect(live?.currentCycleId).toBeTruthy();
      expect(live?.cycleItemsSearched).toBe(1);
      expect(live?.cycleItemsTotal).toBe(1);
      expect(live?.cycleItemsRemaining).toBe(0);
      expect(live?.cycleStartedAt).toBeTruthy();
      expect(live?.cycleCompletedAt ?? null).toBeNull();
      const liveCycleId = live!.currentCycleId as string;
      const liveEvent = (await listSearchEvents(api, instanceId)).find((event) => !event.isDryRun);
      expect(liveEvent).toBeTruthy();

      await api.general.updateConfig({ ...originalGeneral, dryRun: true });
      await triggerSeekerAndWait(api);
      await expect
        .poll(async () => (await listSearchEvents(api, instanceId)).filter((event) => event.isDryRun).length)
        .toBe(1);

      const dry = await instanceStat(api, instanceId);
      expect(dry?.currentCycleId).not.toBe(liveCycleId);
      expect(dry?.currentCycleId).toBeTruthy();
      expect(dry?.cycleItemsSearched).toBe(1);
      expect(dry?.cycleItemsTotal).toBe(1);
      expect(dry?.cycleStartedAt).not.toBe(live?.cycleStartedAt);
      expect(dry?.cycleCompletedAt ?? null).toBeNull();

      expect(dry?.cycleStartedAt).not.toBe(live?.cycleStartedAt);
      expect(dry?.cycleCompletedAt ?? null).toBeNull();
      expect(dry?.itemsTracked).toBe(1);
      expect(dry?.totalSearchCount).toBe(2);
      const dryCycleId = dry!.currentCycleId as string;

      const reset = await api.seeker.resetCycle(instanceId);
      expect(reset.status).toBe(204);

      const afterReset = await instanceStat(api, instanceId);
      expect(afterReset?.currentCycleId).not.toBe(dryCycleId);
      expect(afterReset?.currentCycleId).not.toBe(liveCycleId);
      expect(afterReset?.cycleItemsSearched).toBe(0);
      expect(afterReset?.cycleItemsTotal).toBe(1);
      expect(afterReset?.cycleItemsRemaining).toBe(1);
      expect(afterReset?.lastCycleStartedAt).toBe(dry?.cycleStartedAt);
      expect(afterReset?.lastCycleCompletedAt).not.toBeNull();

      await api.general.updateConfig({ ...originalGeneral, dryRun: false });

      await expect
        .poll(async () => {
          const events = await listSearchEvents(api, instanceId);
          const stat = await instanceStat(api, instanceId);
          return {
            dryEvents: events.filter((event) => event.isDryRun).length,
            totalSearchCount: stat?.totalSearchCount,
          };
        }, { timeout: 30_000 })
        .toEqual({ dryEvents: 0, totalSearchCount: 1 });

      const restored = await instanceStat(api, instanceId);
      expect(restored?.currentCycleId).toBe(liveCycleId);
      expect(restored?.cycleItemsSearched).toBe(live?.cycleItemsSearched);
      expect(restored?.cycleItemsTotal).toBe(live?.cycleItemsTotal);
      expect(restored?.cycleItemsRemaining).toBe(live?.cycleItemsRemaining);
      expect(restored?.cycleStartedAt).toBe(live?.cycleStartedAt);
      expect(restored?.cycleCompletedAt ?? null).toBeNull();
      expect(restored?.itemsTracked).toBe(1);
      expect(restored?.totalSearchCount).toBe(1);

      const liveEventsAfter = await listSearchEvents(api, instanceId);
      expect(liveEventsAfter.filter((event) => !event.isDryRun).some((event) => event.id === liveEvent?.id)).toBe(true);
    } finally {
      await api.general.updateConfig(originalGeneral);
    }
  });
});
