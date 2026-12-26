import { test, expect } from '../fixtures/base';
import type { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken } from '../helpers/app-api';
import { ArrStubs, type MockServers } from '../helpers/mocks';
import {
  arrangeSearchableInstance,
  configureQueueCleanerForRemoval,
  pendingReplacementSearches,
  runQueueCleanerRemoval,
  teardownSearchableInstances,
  triggerSeekerAndWait,
  waitForSearchEvent,
} from '../helpers/seeker-fast';
import { listSearchEvents, RUN_TAG } from '../helpers/seeker-live';

interface QueueRow {
  id: number;
  title: string;
  downloadId: string;
  movieId: number;
}

interface EventRow {
  id: string;
  isDryRun: boolean;
  eventType?: string;
  itemTitle?: string;
}

interface ManualEventRow {
  id: string;
  isDryRun: boolean;
  isResolved: boolean;
  itemTitle?: string;
}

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
}

function failedImportQueueBody(rows: QueueRow[]): string {
  return JSON.stringify({
    page: 1,
    pageSize: rows.length,
    totalRecords: rows.length,
    records: rows.map((row) => ({
      id: row.id,
      movieId: row.movieId,
      title: row.title,
      status: 'completed',
      trackedDownloadStatus: 'warning',
      trackedDownloadState: 'importFailed',
      downloadId: row.downloadId,
      protocol: 'torrent',
      size: 1024,
      sizeleft: 0,
      statusMessages: [{ title: row.title, messages: ['Unable to import automatically'] }],
    })),
  });
}

async function queueCleanerRows(mocks: MockServers, rows: QueueRow[], priority: number): Promise<void> {
  await mocks.arr.stub({
    ...ArrStubs.arrRawQueueStub(failedImportQueueBody(rows)),
    priority,
  });
}

async function eventsFor(api: CleanuparrApi, search: string): Promise<EventRow[]> {
  const body = await (await api.events.list({ search, pageSize: 500 })).json();
  return (body.items ?? []) as EventRow[];
}

async function manualEventsFor(api: CleanuparrApi, search: string): Promise<ManualEventRow[]> {
  const body = await (await api.manualEvents.list({ search, pageSize: 200 })).json();
  return (body.items ?? []) as ManualEventRow[];
}

async function instanceStat(api: CleanuparrApi, instanceId: string): Promise<InstanceStat | undefined> {
  const body = (await (await api.seeker.getSearchStatsSummary()).json()) as {
    perInstanceStats: InstanceStat[];
  };
  return body.perInstanceStats.find((stat) => stat.instanceId === instanceId);
}

test.describe('Dry-run purge keeps live rows', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('keeps live events, manual events, history, cycles and queued searches', async ({ api, mocks }) => {
    test.setTimeout(180_000);

    const token = await loginAndGetToken();
    const title = `Purge Item ${RUN_TAG}`;
    const instanceId = await arrangeSearchableInstance(api, mocks, title, []);
    const originalGeneral = await api.general.getJsonConfig();
    const pendingStart = await pendingReplacementSearches(api);
    expect(pendingStart).toBe(0);

    const liveContent: QueueRow = {
      id: 8101,
      title: `Purge Live Replacement ${RUN_TAG}`,
      downloadId: `purge-live-replacement-${RUN_TAG}`,
      movieId: 9001,
    };
    const liveManual: QueueRow = {
      id: 8102,
      title: `Purge Live Manual ${RUN_TAG}`,
      downloadId: `purge-live-manual-${RUN_TAG}`,
      movieId: 0,
    };
    const dryContent: QueueRow = {
      id: 8103,
      title: `Purge Dry Replacement ${RUN_TAG}`,
      downloadId: `purge-dry-replacement-${RUN_TAG}`,
      movieId: 9002,
    };
    const dryManual: QueueRow = {
      id: 8104,
      title: `Purge Dry Manual ${RUN_TAG}`,
      downloadId: `purge-dry-manual-${RUN_TAG}`,
      movieId: 0,
    };

    try {
      await configureQueueCleanerForRemoval(api);
      const configured = await api.queueCleaner.getJsonConfig();
      const patched = await api.queueCleaner.updateConfig({ ...configured, processNoContentId: true });
      expect(patched.ok).toBe(true);

      await mocks.arr.stub({ ...ArrStubs.arrQueueDeleteStub(), priority: 1 });

      // Live search event, history row and cycle.
      await triggerSeekerAndWait(api);
      await waitForSearchEvent(api, instanceId, title);
      const liveStat = await instanceStat(api, instanceId);
      expect(liveStat?.currentCycleId).toBeTruthy();
      expect(liveStat?.itemsTracked).toBe(1);
      expect(liveStat?.totalSearchCount).toBe(1);
      const liveCycleId = liveStat!.currentCycleId as string;

      // Live queued replacement search and manual event, alongside live events.
      await queueCleanerRows(mocks, [liveContent, liveManual], 2);
      await runQueueCleanerRemoval(api, token);
      await expect.poll(async () => (await manualEventsFor(api, RUN_TAG)).length).toBe(1);

      const liveEvents = await eventsFor(api, RUN_TAG);
      expect(liveEvents.length).toBeGreaterThan(0);
      expect(liveEvents.every((event) => !event.isDryRun)).toBe(true);
      const liveEventIds = liveEvents.map((event) => event.id);
      const liveManualEvents = await manualEventsFor(api, RUN_TAG);
      expect(liveManualEvents).toHaveLength(1);
      const liveManualId = liveManualEvents[0].id;

      await api.general.updateConfig({ ...originalGeneral, dryRun: true });

      // Dry search event, history row and cycle.
      await triggerSeekerAndWait(api);
      await expect
        .poll(async () => (await listSearchEvents(api, instanceId)).filter((event) => event.isDryRun).length)
        .toBe(1);
      const dryStat = await instanceStat(api, instanceId);
      expect(dryStat?.currentCycleId).toBeTruthy();
      expect(dryStat?.currentCycleId).not.toBe(liveCycleId);
      expect(dryStat?.itemsTracked).toBe(1);
      expect(dryStat?.totalSearchCount).toBe(2);
      const dryCycleId = dryStat!.currentCycleId as string;

      // Dry queued replacement search and manual event, plus dry events.
      await queueCleanerRows(mocks, [dryContent, dryManual], 1);
      await runQueueCleanerRemoval(api, token);
      await expect
        .poll(async () => {
          const manuals = await manualEventsFor(api, RUN_TAG);
          return manuals.filter((event) => event.isDryRun).length;
        })
        .toBe(1);
      expect(await pendingReplacementSearches(api)).toBe(2);

      const dryManualEvent = (await manualEventsFor(api, RUN_TAG)).find((event) => event.isDryRun);
      expect(dryManualEvent).toBeTruthy();
      const dryEventIds = (await eventsFor(api, RUN_TAG)).filter((event) => event.isDryRun).map((event) => event.id);
      expect(dryEventIds.length).toBeGreaterThan(0);

      await api.general.updateConfig({ ...originalGeneral, dryRun: false });

      await expect
        .poll(
          async () => {
            const events = await eventsFor(api, RUN_TAG);
            const manuals = await manualEventsFor(api, RUN_TAG);
            const stat = await instanceStat(api, instanceId);
            return {
              pending: await pendingReplacementSearches(api),
              dryEvents: events.filter((event) => event.isDryRun).length,
              dryManuals: manuals.filter((event) => event.isDryRun).length,
              currentCycleId: stat?.currentCycleId,
              totalSearchCount: stat?.totalSearchCount,
              itemsTracked: stat?.itemsTracked,
            };
          },
          { timeout: 30_000, intervals: [500] },
        )
        .toEqual({
          pending: 1,
          dryEvents: 0,
          dryManuals: 0,
          currentCycleId: liveCycleId,
          totalSearchCount: 1,
          itemsTracked: 1,
        });

      const eventsAfter = await eventsFor(api, RUN_TAG);
      expect(eventsAfter.filter((event) => event.isDryRun)).toHaveLength(0);
      expect(eventsAfter.length).toBe(liveEventIds.length);
      for (const id of liveEventIds) {
        expect(eventsAfter.some((event) => event.id === id)).toBe(true);
      }
      for (const id of dryEventIds) {
        expect(eventsAfter.some((event) => event.id === id)).toBe(false);
      }

      const manualsAfter = await manualEventsFor(api, RUN_TAG);
      expect(manualsAfter).toHaveLength(1);
      expect(manualsAfter[0].id).toBe(liveManualId);
      expect(manualsAfter[0].isDryRun).toBe(false);
      expect(manualsAfter[0].isResolved).toBe(false);
      expect(manualsAfter.map((event) => event.id)).not.toContain(dryManualEvent!.id);

      const restored = await instanceStat(api, instanceId);
      expect(restored?.currentCycleId).toBe(liveCycleId);
      expect(restored?.currentCycleId).not.toBe(dryCycleId);
      expect(restored?.cycleItemsSearched).toBe(liveStat?.cycleItemsSearched);
      expect(restored?.cycleItemsTotal).toBe(liveStat?.cycleItemsTotal);
      expect(restored?.cycleItemsRemaining).toBe(liveStat?.cycleItemsRemaining);
      expect(restored?.cycleStartedAt).toBe(liveStat?.cycleStartedAt);
      expect(restored?.cycleCompletedAt ?? null).toBeNull();
    } finally {
      await api.general.updateConfig(originalGeneral);
    }
  });
});
