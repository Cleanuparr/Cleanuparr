import type { HubConnection } from '@microsoft/signalr';
import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { buildHubConnection, waitForEvent } from '../helpers/api/signalr';
import { expectKeys } from '../helpers/contract';
import { ArrStubs } from '../helpers/mocks';
import { adminTokens } from '../helpers/test-lifecycle';

const DOWNLOAD_ID = 'HASH-SIGNALR-WIRE';
const TITLE = 'signalr.wire.shape.s01e01';
const RECORD_ID = 9101;

// No seriesId and no episodeId, so the removal skips the search and files a manual event.
const QUEUE_BODY = `{
  "page": 1,
  "pageSize": 50,
  "totalRecords": 1,
  "records": [
    {
      "id": ${RECORD_ID},
      "title": "${TITLE}",
      "status": "completed",
      "trackedDownloadStatus": "warning",
      "trackedDownloadState": "importFailed",
      "downloadId": "${DOWNLOAD_ID}",
      "protocol": "torrent",
      "size": 1000,
      "sizeleft": 0,
      "statusMessages": [
        { "title": "${TITLE}", "messages": ["Unable to import automatically"] }
      ]
    }
  ]
}`;

const EVENT_KEYS = [
  'arrInstanceId',
  'cleanReason',
  'cleanedCategory',
  'completedAt',
  'cycleId',
  'deleteReason',
  'downloadClientId',
  'eventType',
  'failedImportReasons',
  'grabbedItems',
  'id',
  'isCategoryTag',
  'isDryRun',
  'itemHash',
  'itemTitle',
  'jobRunId',
  'message',
  'newCategory',
  'oldCategory',
  'orphanedDestinationPath',
  'orphanedSourcePath',
  'removeFromClient',
  'searchReason',
  'searchStatus',
  'searchType',
  'seedRatio',
  'seedingTimeHours',
  'severity',
  'strikeCount',
  'strikeId',
  'timestamp',
  'trackingId',
];

const MANUAL_EVENT_KEYS = [
  'downloadClientName',
  'downloadClientType',
  'id',
  'instanceType',
  'instanceUrl',
  'isDryRun',
  'isResolved',
  'itemHash',
  'itemTitle',
  'jobRunId',
  'message',
  'resolvedAt',
  'severity',
  'strikeCount',
  'timestamp',
  'type',
];

const STRIKE_KEYS = ['createdAt', 'downloadId', 'id', 'isDryRun', 'title', 'type'];

const LOG_KEYS = [
  'category',
  'downloadClientName',
  'downloadClientType',
  'exception',
  'instanceName',
  'jobName',
  'jobRunId',
  'level',
  'message',
  'timestamp',
];

const JOB_KEYS = ['jobType', 'lastRunError', 'lastRunStatus', 'name', 'nextRunTime', 'previousRunTime', 'schedule', 'status'];

function connect(): HubConnection {
  return buildHubConnection({
    accessToken: adminTokens().accessToken,
    hubUrl: '/api/hubs/app',
  });
}

async function hubArray(
  connection: HubConnection,
  method: string,
  eventName: string,
  ...args: unknown[]
): Promise<unknown[]> {
  const received = waitForEvent<unknown[]>(connection, eventName);
  await connection.invoke(method, ...args);
  return received;
}

/** The hub replies with an empty array until the job run lands its rows. */
async function hubArrayWhenFilled(
  connection: HubConnection,
  method: string,
  eventName: string,
  ...args: unknown[]
): Promise<unknown[]> {
  let payload: unknown[] = [];
  await expect
    .poll(
      async () => {
        payload = await hubArray(connection, method, eventName, ...args);
        return payload.length;
      },
      { timeout: 90_000, intervals: [1_000] },
    )
    .toBeGreaterThan(0);
  return payload;
}

test.describe('SignalR — app hub', () => {
  test('hub replies keep their wire shape', async ({ api, mocks }) => {
    test.setTimeout(180_000);

    await ArrStubs.applyArrDefaults(mocks.arr);
    await mocks.arr.stub(ArrStubs.arrRawQueueStub(QUEUE_BODY));
    await mocks.arr.stub(ArrStubs.arrQueueDeleteStub());

    const current = await (await api.queueCleaner.getConfig()).json();
    const qc = await api.queueCleaner.updateConfig({
      ...current,
      processNoContentId: true,
      failedImport: {
        ...current.failedImport,
        maxStrikes: 3,
        patternMode: 'Include',
        patterns: ['Unable to import automatically'],
      },
    });
    expect(qc.ok, `queue cleaner updateConfig: ${qc.status}`).toBe(true);

    const created = await api.arr.createInstance('sonarr', {
      name: 'sonarr-signalr-wire',
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'k',
      version: 3,
      enabled: true,
    });
    expect(created.ok, `createInstance: ${created.status}`).toBe(true);
    const instanceId = (await created.json()).id as string;

    const connection = connect();
    try {
      await connection.start();
      expect(connection.state).toBe('Connected');

      const pushedEventPromise = waitForEvent<Record<string, unknown>>(
        connection,
        'EventReceived',
        (payload) =>
          payload.eventType === 'FailedImportStrike' &&
          String(payload.itemHash ?? '').toUpperCase() === DOWNLOAD_ID,
        120_000,
      );
      const pushedStrikePromise = waitForEvent<Record<string, unknown>>(
        connection,
        'StrikeReceived',
        (payload) => String(payload.downloadId ?? '').toUpperCase() === DOWNLOAD_ID,
        120_000,
      );
      const pushedManualPromise = waitForEvent<Record<string, unknown>>(
        connection,
        'ManualEventReceived',
        (payload) =>
          payload.type === 'SearchNotTriggered' &&
          String(payload.itemHash ?? '').toLowerCase() === DOWNLOAD_ID.toLowerCase(),
        120_000,
      );

      // Removal needs three strikes, one per run.
      await expect
        .poll(
          async () => {
            await api.jobs.trigger('QueueCleaner');
            return (await ArrStubs.readDeletes(mocks.arr)).length;
          },
          { timeout: 120_000, intervals: [2_000] },
        )
        .toBeGreaterThan(0);

      const pushedEvent = await pushedEventPromise;
      expectKeys(pushedEvent, EVENT_KEYS);
      expect(pushedEvent).toMatchObject({
        eventType: 'FailedImportStrike',
        itemTitle: TITLE,
        isDryRun: false,
        strikeCount: 1,
      });
      expect(String(pushedEvent.itemHash).toUpperCase()).toBe(DOWNLOAD_ID);

      const pushedStrike = await pushedStrikePromise;
      expectKeys(pushedStrike, STRIKE_KEYS);
      expect(pushedStrike).toMatchObject({
        type: 'FailedImport',
        title: TITLE,
        isDryRun: false,
      });
      expect(String(pushedStrike.downloadId).toUpperCase()).toBe(DOWNLOAD_ID);

      const pushedManual = await pushedManualPromise;
      expectKeys(pushedManual, MANUAL_EVENT_KEYS);
      expect(pushedManual).toMatchObject({
        type: 'SearchNotTriggered',
        itemTitle: TITLE,
        severity: 'Warning',
        isResolved: false,
        isDryRun: false,
        resolvedAt: null,
      });
      expect(String(pushedManual.itemHash).toLowerCase()).toBe(DOWNLOAD_ID.toLowerCase());

      const events = (await hubArrayWhenFilled(
        connection,
        'GetRecentEvents',
        'EventsReceived',
        5,
      )) as Array<Record<string, unknown>>;
      expectKeys(events[0], EVENT_KEYS);
      for (let i = 1; i < events.length; i++) {
        expect(Date.parse(events[i - 1].timestamp as string)).toBeGreaterThanOrEqual(
          Date.parse(events[i].timestamp as string),
        );
      }
      const ourEvents = events.filter(
        (event) => String(event.itemHash ?? '').toUpperCase() === DOWNLOAD_ID,
      );
      expect(ourEvents.length).toBeGreaterThan(0);
      expect(ourEvents.every((event) => event.isDryRun === false)).toBe(true);
      // The job can still write events between two queries.
      await expect(async () => {
        const [latest] = (await hubArray(connection, 'GetRecentEvents', 'EventsReceived', 5)) as Array<
          Record<string, unknown>
        >;
        const newestEvent = (await hubArray(connection, 'GetRecentEvents', 'EventsReceived', 1)) as Array<
          Record<string, unknown>
        >;
        expect(newestEvent).toHaveLength(1);
        expect(newestEvent[0].timestamp).toBe(latest.timestamp);
      }).toPass({ timeout: 10_000 });
      const manyEvents = await hubArray(connection, 'GetRecentEvents', 'EventsReceived', 1000);
      expect(manyEvents.length).toBeLessThanOrEqual(100);

      const manualEvents = (await hubArrayWhenFilled(
        connection,
        'GetRecentManualEvents',
        'ManualEventsReceived',
        100,
      )) as Array<Record<string, unknown>>;
      expectKeys(manualEvents[0], MANUAL_EVENT_KEYS);
      expect(manualEvents.length).toBeLessThanOrEqual(100);
      for (const event of manualEvents) {
        expect(event.isResolved).toBe(false);
      }
      for (let i = 1; i < manualEvents.length; i++) {
        expect(Date.parse(manualEvents[i - 1].timestamp as string)).toBeLessThanOrEqual(
          Date.parse(manualEvents[i].timestamp as string),
        );
      }
      const ourManual = manualEvents.find(
        (event) => String(event.itemHash ?? '').toLowerCase() === DOWNLOAD_ID.toLowerCase(),
      );
      expect(ourManual).toMatchObject({
        type: 'SearchNotTriggered',
        itemTitle: TITLE,
        severity: 'Warning',
        isResolved: false,
        isDryRun: false,
      });
      const oneManual = (await hubArray(
        connection,
        'GetRecentManualEvents',
        'ManualEventsReceived',
        1,
      )) as Array<Record<string, unknown>>;
      expect(oneManual).toHaveLength(1);
      expect(oneManual[0].id).toBe(manualEvents[0].id);

      const resolve = await api.manualEvents.resolve(ourManual!.id as string);
      expect(resolve.status).toBe(200);
      const unresolvedManual = (await hubArray(
        connection,
        'GetRecentManualEvents',
        'ManualEventsReceived',
        100,
      )) as Array<Record<string, unknown>>;
      expect(unresolvedManual.some((event) => event.id === ourManual!.id)).toBe(false);
      expect(unresolvedManual.every((event) => event.isResolved === false)).toBe(true);

      const strikes = (await hubArrayWhenFilled(
        connection,
        'GetRecentStrikes',
        'StrikesReceived',
        5,
      )) as Array<Record<string, unknown>>;
      expectKeys(strikes[0], STRIKE_KEYS);
      expect(strikes[0]).toMatchObject({
        title: TITLE,
        type: 'FailedImport',
        isDryRun: false,
      });
      expect(String(strikes[0].downloadId).toUpperCase()).toBe(DOWNLOAD_ID);
      expect(strikes.length).toBeLessThanOrEqual(5);
      for (let i = 1; i < strikes.length; i++) {
        expect(Date.parse(strikes[i - 1].createdAt as string)).toBeGreaterThanOrEqual(
          Date.parse(strikes[i].createdAt as string),
        );
      }
      const oneStrike = (await hubArray(
        connection,
        'GetRecentStrikes',
        'StrikesReceived',
        1,
      )) as Array<Record<string, unknown>>;
      expect(oneStrike).toHaveLength(1);
      expect(oneStrike[0].id).toBe(strikes[0].id);

      const logs = await hubArrayWhenFilled(connection, 'GetRecentLogs', 'LogsReceived');
      expectKeys(logs[0], LOG_KEYS);

      const jobs = await hubArrayWhenFilled(connection, 'GetJobStatus', 'JobsStatusUpdate');
      expectKeys(jobs[0], JOB_KEYS);
    } finally {
      await connection.stop().catch(() => undefined);
      await api.arr.deleteInstance('sonarr', instanceId);
      await api.queueCleaner.updateConfig(current);
    }
  });

  test('AppStatusUpdated and HealthSnapshot are pushed on connect', async () => {
    const connection = connect();
    const statusPromise = waitForEvent<Record<string, unknown>>(connection, 'AppStatusUpdated');
    const snapshotPromise = waitForEvent<Record<string, unknown>>(connection, 'HealthSnapshot');
    await connection.start();

    try {
      expectKeys(await statusPromise, ['currentVersion', 'latestVersion']);
      const snapshot = await snapshotPromise;
      expectKeys(snapshot, ['clients', 'arrs']);
    } finally {
      await connection.stop();
    }
  });

  test('connection without token is rejected', async () => {
    const connection = buildHubConnection({
      accessToken: '',
      hubUrl: '/api/hubs/app',
    });
    await expect(connection.start()).rejects.toThrow();
  });
});
