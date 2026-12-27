import { randomUUID } from 'node:crypto';
import { test, expect, TEST_CONFIG } from '../fixtures/base';
import type { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { ArrStubs } from '../helpers/mocks';
import { configureQuietQueueCleaner } from '../helpers/queue-check';

interface StatsBody {
  events: {
    total: number;
    byType: Record<string, number>;
    bySeverity: Record<string, number>;
  };
  strikes: {
    total: number;
    byType: Record<string, number>;
    recovered: number;
  };
  removals: {
    total: number;
    byReason: Record<string, number>;
  };
  cleaned: { total: number };
  searches: { total: number };
  jobs: {
    total: number;
    byType: Record<
      string,
      { total?: number; completed?: number; failed?: number; lastRunStatus?: string | null } | undefined
    >;
  };
  health: { downloadClients: unknown[]; arrInstances: unknown[] };
  timeframeHours: number;
}

interface TimelineBucket {
  date: string;
  count: number;
}

interface EventItem {
  id: string;
  eventType: string;
  severity: string;
  message: string;
  timestamp: string;
  isDryRun: boolean;
  itemHash?: string | null;
  itemTitle?: string | null;
}

function nonZeroDelta(before: Record<string, number>, after: Record<string, number>): Record<string, number> {
  const keys = new Set([...Object.keys(before), ...Object.keys(after)]);
  const delta: Record<string, number> = {};
  for (const key of keys) {
    const diff = (after[key] ?? 0) - (before[key] ?? 0);
    if (diff !== 0) {
      delta[key] = diff;
    }
  }
  return delta;
}

function sumBuckets(buckets: TimelineBucket[]): number {
  return buckets.reduce((sum, bucket) => sum + bucket.count, 0);
}

function bucketStart(timestamp: string): number {
  return Math.floor(Date.parse(timestamp) / 3_600_000) * 3_600_000;
}

function bucketCount(buckets: TimelineBucket[], start: number): number {
  const bucket = buckets.find((entry) => Date.parse(entry.date) === start);
  return bucket?.count ?? 0;
}

function expectBucketDeltas(
  before: TimelineBucket[],
  after: TimelineBucket[],
  expected: Record<number, number>,
): void {
  const starts = new Set([...before, ...after].map((bucket) => Date.parse(bucket.date)));
  for (const start of starts) {
    expect(bucketCount(after, start) - bucketCount(before, start), `bucket ${start}`).toBe(
      expected[start] ?? 0,
    );
  }
}

async function stats(api: CleanuparrApi, includeDryRun = false): Promise<StatsBody> {
  const res = await api.stats.get({ hours: 24, includeDryRun });
  expect(res.status).toBe(200);
  return (await res.json()) as StatsBody;
}

async function timeline(
  api: CleanuparrApi,
  metric: string,
  includeDryRun = false,
): Promise<TimelineBucket[]> {
  const res = await api.stats.timeline({ metric, hours: 24, bucket: 'hour', includeDryRun });
  expect(res.status).toBe(200);
  return (await res.json()) as TimelineBucket[];
}

async function eventsMatching(api: CleanuparrApi, search: string): Promise<EventItem[]> {
  const body = await (await api.events.list({ search, pageSize: 100 })).json();
  return (body.items ?? []) as EventItem[];
}

test.describe('Core — stats v2', () => {
  test('GET /api/v2/stats returns every section', async ({ api }) => {
    const res = await api.stats.get();
    expect(res.status).toBe(200);
    const body = await res.json();
    for (const section of ['events', 'strikes', 'removals', 'cleaned', 'searches', 'jobs', 'health']) {
      expect(body).toHaveProperty(section);
    }
    expect(body.timeframeHours).toBe(168);
    expect(typeof body.generatedAt).toBe('string');
  });

  test('GET echoes the requested timeframe and clamps it', async ({ api }) => {
    const inRange = await (await api.stats.get({ hours: 24 })).json();
    expect(inRange.timeframeHours).toBe(24);

    const tooLow = await (await api.stats.get({ hours: 0 })).json();
    expect(tooLow.timeframeHours).toBe(1);

    const tooHigh = await (await api.stats.get({ hours: 100_000 })).json();
    expect(tooHigh.timeframeHours).toBe(8760);
  });

  test('GET breaks events down by type and severity for seeded events', async ({ api, mocks }) => {
    const baseline = await stats(api);
    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const name = `stats-live-${suffix}`;
    const apiKey = `stats-live-key-${suffix}`;
    const created = await api.arr.createInstance('radarr', {
      name,
      url: 'http://localhost:1',
      apiKey,
      version: 3,
      enabled: true,
    });
    expect(created.status).toBeLessThan(300);
    const instanceId = (await created.json()).id as string;

    try {
      await api.health.checkAll();
      await expect.poll(async () => (await eventsMatching(api, name)).length, { timeout: 20_000 }).toBe(1);

      await mocks.arr.stub(ArrStubs.arrHealthStub());
      const updated = await api.arr.updateInstance('radarr', instanceId, {
        name,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey,
        version: 3,
        enabled: true,
      });
      expect(updated.ok).toBe(true);
      await api.health.checkAll();
      await expect.poll(async () => (await eventsMatching(api, name)).length, { timeout: 20_000 }).toBe(2);

      const body = await stats(api);
      const typeDelta = nonZeroDelta(baseline.events.byType, body.events.byType);
      expect(typeDelta).toEqual({ ArrUnreachable: 1, ArrRecovered: 1 });
      expect(body.events.total - baseline.events.total).toBe(2);
      expect(nonZeroDelta(baseline.events.bySeverity, body.events.bySeverity)).toEqual({
        Warning: 1,
        Information: 1,
      });

      expect(body.events.total).toBe(
        Object.values(body.events.byType).reduce((sum, count) => sum + count, 0),
      );
      expect(body.events.total).toBe(
        Object.values(body.events.bySeverity).reduce((sum, count) => sum + count, 0),
      );

      const seeded = await eventsMatching(api, name);
      expect(seeded.map((event) => event.eventType).sort()).toEqual(['ArrRecovered', 'ArrUnreachable']);
      expect(seeded.find((event) => event.eventType === 'ArrUnreachable')?.severity).toBe('Warning');
      expect(seeded.find((event) => event.eventType === 'ArrRecovered')?.severity).toBe('Information');
    } finally {
      await api.arr.deleteInstance('radarr', instanceId);
    }
  });

  test('GET reports health for clients and arr instances', async ({ api }) => {
    const body = await (await api.stats.get()).json();
    expect(Array.isArray(body.health.downloadClients)).toBe(true);
    expect(Array.isArray(body.health.arrInstances)).toBe(true);
  });

  test('GET /api/v2/stats/timeline returns exact buckets for seeded events', async ({ api, mocks }) => {
    const beforeDefault = await timeline(api, 'events');
    const beforeAll = await timeline(api, 'events', true);
    const beforeRecovered = await timeline(api, 'recovered', true);

    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const name = `stats-timeline-${suffix}`;
    const created = await api.arr.createInstance('radarr', {
      name,
      url: 'http://localhost:1',
      apiKey: `stats-timeline-key-${suffix}`,
      version: 3,
      enabled: true,
    });
    expect(created.status).toBeLessThan(300);
    const instanceId = (await created.json()).id as string;

    try {
      await mocks.arr.stub(ArrStubs.arrHealthStub());
      await api.health.checkAll();
      await expect.poll(async () => (await eventsMatching(api, name)).length, { timeout: 20_000 }).toBe(1);
      const event = (await eventsMatching(api, name))[0];
      const expectedStart = bucketStart(event.timestamp);

      const afterDefault = await timeline(api, 'events');
      const afterAll = await timeline(api, 'events', true);
      const starts = afterDefault.map((bucket) => Date.parse(bucket.date));
      expect(starts).toEqual(Array.from({ length: 25 }, (_, hour) => starts[0] + hour * 3_600_000));
      expect(sumBuckets(afterDefault) - sumBuckets(beforeDefault)).toBe(1);
      expect(sumBuckets(afterAll) - sumBuckets(beforeAll)).toBe(1);
      expectBucketDeltas(beforeDefault, afterDefault, { [expectedStart]: 1 });
      expectBucketDeltas(beforeAll, afterAll, { [expectedStart]: 1 });

      const afterRecovered = await timeline(api, 'recovered', true);
      expect(sumBuckets(afterRecovered) - sumBuckets(beforeRecovered)).toBe(0);
      expectBucketDeltas(beforeRecovered, afterRecovered, {});
    } finally {
      await api.arr.deleteInstance('radarr', instanceId);
    }
  });

  test('counts dry-run events only with includeDryRun across stats and timeline', async ({ api, mocks }) => {
    test.setTimeout(90_000);

    const baselineDefault = await stats(api);
    const baselineAll = await stats(api, true);
    const timelineBeforeDefault = await timeline(api, 'events');
    const timelineBeforeAll = await timeline(api, 'events', true);
    const strikesBeforeDefault = await timeline(api, 'strikesIssued');
    const strikesBeforeAll = await timeline(api, 'strikesIssued', true);
    const recoveredBefore = await timeline(api, 'recovered', true);
    const removedBefore = await timeline(api, 'removed', true);
    const malwareBefore = await timeline(api, 'malwareBlocked', true);

    const originalGeneral = await api.general.getJsonConfig();
    const originalQueueCleaner = await api.queueCleaner.getJsonConfig();
    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const radarrName = `stats-dry-live-${suffix}`;
    const strikeTitle = `Stats Dry Strike ${suffix}`;
    const strikeHash = `STATS-DRY-STRIKE-${suffix}`;
    let radarrId = '';
    let sonarrId = '';

    try {
      const radarr = await api.arr.createInstance('radarr', {
        name: radarrName,
        url: 'http://localhost:1',
        apiKey: `stats-dry-radarr-${suffix}`,
        version: 3,
        enabled: true,
      });
      expect(radarr.status).toBeLessThan(300);
      radarrId = (await radarr.json()).id as string;
      await api.health.checkAll();
      await expect.poll(async () => (await eventsMatching(api, radarrName)).length, { timeout: 20_000 }).toBe(1);
      const liveEvent = (await eventsMatching(api, radarrName))[0];
      expect(liveEvent.eventType).toBe('ArrUnreachable');
      expect(liveEvent.isDryRun).toBe(false);

      await api.general.updateConfig({ ...originalGeneral, dryRun: true });
      await configureQuietQueueCleaner(api, {
        failedImport: {
          ...(originalQueueCleaner.failedImport as Record<string, unknown>),
          maxStrikes: 3,
          skipIfNotFoundInClient: false,
          patternMode: 'Include',
          patterns: ['Unable to import automatically'],
        },
      });

      const sonarr = await api.arr.createInstance('sonarr', {
        name: `stats-dry-sonarr-${suffix}`,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: `stats-dry-sonarr-key-${suffix}`,
        version: 3,
        enabled: true,
      });
      expect(sonarr.status).toBeLessThan(300);
      sonarrId = (await sonarr.json()).id as string;

      const queueBody = JSON.stringify({
        page: 1,
        pageSize: 1,
        totalRecords: 1,
        records: [
          {
            id: 6401,
            seriesId: 1,
            episodeId: 1,
            title: strikeTitle,
            status: 'warning',
            trackedDownloadStatus: 'warning',
            trackedDownloadState: 'importFailed',
            downloadId: strikeHash,
            protocol: 'torrent',
            size: 1024,
            sizeleft: 0,
            statusMessages: [{ title: strikeTitle, messages: ['Unable to import automatically'] }],
          },
        ],
      });
      await mocks.arr.stub({ ...ArrStubs.arrRawQueueStub(queueBody), priority: 1 });

      await runJob(await loginAndGetToken(), 'QueueCleaner');
      await expect.poll(async () => (await eventsMatching(api, strikeTitle)).length, { timeout: 30_000 }).toBe(1);
      const dryEvent = (await eventsMatching(api, strikeTitle))[0];
      expect(dryEvent.eventType).toBe('FailedImportStrike');
      expect(dryEvent.isDryRun).toBe(true);
      expect(dryEvent.itemHash).toBe(strikeHash.toLowerCase());

      const defaultStats = await stats(api);
      const allStats = await stats(api, true);

      expect(nonZeroDelta(baselineDefault.events.byType, defaultStats.events.byType)).toEqual({
        ArrUnreachable: 1,
      });
      expect(nonZeroDelta(baselineAll.events.byType, allStats.events.byType)).toEqual({
        ArrUnreachable: 1,
        FailedImportStrike: 1,
      });
      expect(defaultStats.events.total - baselineDefault.events.total).toBe(1);
      expect(allStats.events.total - baselineAll.events.total).toBe(2);
      expect(nonZeroDelta(baselineDefault.events.bySeverity, defaultStats.events.bySeverity)).toEqual({
        Warning: 1,
      });
      expect(nonZeroDelta(baselineAll.events.bySeverity, allStats.events.bySeverity)).toEqual({
        Warning: 1,
        Important: 1,
      });

      expect(defaultStats.strikes.total - baselineDefault.strikes.total).toBe(0);
      expect(allStats.strikes.total - baselineAll.strikes.total).toBe(1);
      expect(nonZeroDelta(baselineAll.strikes.byType, allStats.strikes.byType)).toEqual({ FailedImport: 1 });
      expect(allStats.strikes.recovered - baselineAll.strikes.recovered).toBe(0);
      expect(defaultStats.removals.total - baselineDefault.removals.total).toBe(0);
      expect(allStats.removals.total - baselineAll.removals.total).toBe(0);
      expect(allStats.cleaned.total - baselineAll.cleaned.total).toBe(0);
      expect(allStats.searches.total - baselineAll.searches.total).toBe(0);

      const jobsBefore = baselineAll.jobs.byType.QueueCleaner?.total ?? 0;
      const jobsAfter = allStats.jobs.byType.QueueCleaner?.total ?? 0;
      expect(jobsAfter - jobsBefore).toBe(1);
      expect(allStats.jobs.byType.QueueCleaner?.lastRunStatus).toBe('Completed');

      const timelineAfterDefault = await timeline(api, 'events');
      const timelineAfterAll = await timeline(api, 'events', true);
      const liveBucket = bucketStart(liveEvent.timestamp);
      const dryBucket = bucketStart(dryEvent.timestamp);
      const expectedLiveBuckets: Record<number, number> = { [liveBucket]: 1 };
      const expectedAllBuckets: Record<number, number> = { ...expectedLiveBuckets };
      expectedAllBuckets[dryBucket] = (expectedAllBuckets[dryBucket] ?? 0) + 1;
      expect(sumBuckets(timelineAfterDefault) - sumBuckets(timelineBeforeDefault)).toBe(1);
      expect(sumBuckets(timelineAfterAll) - sumBuckets(timelineBeforeAll)).toBe(2);
      expectBucketDeltas(timelineBeforeDefault, timelineAfterDefault, expectedLiveBuckets);
      expectBucketDeltas(timelineBeforeAll, timelineAfterAll, expectedAllBuckets);

      const strikesAfterDefault = await timeline(api, 'strikesIssued');
      const strikesAfterAll = await timeline(api, 'strikesIssued', true);
      expect(sumBuckets(strikesAfterDefault) - sumBuckets(strikesBeforeDefault)).toBe(0);
      expect(sumBuckets(strikesAfterAll) - sumBuckets(strikesBeforeAll)).toBe(1);
      expectBucketDeltas(strikesBeforeDefault, strikesAfterDefault, {});
      expectBucketDeltas(strikesBeforeAll, strikesAfterAll, { [dryBucket]: 1 });

      const recoveredAfter = await timeline(api, 'recovered', true);
      const removedAfter = await timeline(api, 'removed', true);
      const malwareAfter = await timeline(api, 'malwareBlocked', true);
      expect(sumBuckets(recoveredAfter) - sumBuckets(recoveredBefore)).toBe(0);
      expect(sumBuckets(removedAfter) - sumBuckets(removedBefore)).toBe(0);
      expect(sumBuckets(malwareAfter) - sumBuckets(malwareBefore)).toBe(0);
      expectBucketDeltas(recoveredBefore, recoveredAfter, {});
      expectBucketDeltas(removedBefore, removedAfter, {});
      expectBucketDeltas(malwareBefore, malwareAfter, {});
    } finally {
      await api.general.updateConfig(originalGeneral);
      await api.queueCleaner.updateConfig(originalQueueCleaner);
      if (sonarrId) {
        await api.arr.deleteInstance('sonarr', sonarrId);
      }
      if (radarrId) {
        await api.arr.deleteInstance('radarr', radarrId);
      }
    }
  });

  test('GET timeline rejects an unsupported bucket size', async ({ api }) => {
    const res = await api.stats.timeline({ metric: 'events', bucket: 'fortnight' });
    expect(res.status).toBe(400);
  });

  test('GET requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.stats.get();
    expect(res.status).toBe(401);

    const timeline = await anonymousApi.stats.timeline();
    expect(timeline.status).toBe(401);
  });
});
