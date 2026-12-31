import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { runCleanup } from '../helpers/download-cleaner';
import type { LoggedRequest } from '../helpers/mocks';
import { WireMockClient } from '../helpers/mocks/wiremock-client';
import {
  cleanupQueueCheckEnvironment,
  eventsFor,
  setupQueueCheckEnvironment,
  stubQbitMock,
  uniqueHash,
} from '../helpers/queue-check';
import { farFutureCron, test, expect, TEST_CONFIG } from '../fixtures/base';

interface HistoryRow {
  BookID: string;
  NZBtitle: string;
  NZBurl: string;
  Status: string;
  NZBmode: string;
  Source: string;
  DownloadID: string;
  AuxInfo: string;
  Origin: string;
}

interface RowCase {
  status: string;
  bookId: string;
  hash: string;
  title: string;
}

function historyRow(row: RowCase): HistoryRow {
  return {
    BookID: row.bookId,
    NZBtitle: row.title,
    NZBurl: '',
    Status: row.status,
    NZBmode: 'Torrent',
    Source: 'QBITTORRENT',
    DownloadID: row.hash,
    AuxInfo: 'eBook',
    Origin: 'new',
  };
}

async function stubLazyLibrarian(arr: WireMockClient, rows: HistoryRow[]): Promise<void> {
  await arr.stubMany([
    {
      priority: 1,
      request: {
        method: 'GET',
        urlPath: '/api',
        queryParameters: { cmd: { equalTo: 'getHistory' } },
      },
      response: { status: 200, jsonBody: rows, headers: { 'Content-Type': 'application/json' } },
    },
    {
      priority: 1,
      request: {
        method: 'GET',
        urlPath: '/api',
        queryParameters: { cmd: { equalTo: 'getDownloadProgress' } },
      },
      response: { status: 200, jsonBody: { Success: true, Data: { progress: -1 } } },
    },
    {
      priority: 1,
      request: {
        method: 'GET',
        urlPath: '/api',
        queryParameters: { cmd: { equalTo: 'queueBook' } },
      },
      response: { status: 200, body: 'OK', headers: { 'Content-Type': 'text/plain' } },
    },
    {
      priority: 1,
      request: {
        method: 'GET',
        urlPath: '/api',
        queryParameters: { cmd: { equalTo: 'searchBook' } },
      },
      response: { status: 200, body: 'OK', headers: { 'Content-Type': 'text/plain' } },
    },
    {
      priority: 100,
      request: { method: 'GET', urlPath: '/api' },
      response: { status: 200, body: 'OK', headers: { 'Content-Type': 'text/plain' } },
    },
  ]);
}

function paramOf(request: LoggedRequest, name: string): string {
  return new URL(request.url, 'http://wiremock').searchParams.get(name) ?? '';
}

let baselineQc: Record<string, unknown>;
let token: string;
let admin: CleanuparrApi;
const ruleIds: string[] = [];
const instanceIds: string[] = [];
const OTHER_STATUSES = ['Wanted', 'Skipped', 'Have', 'Ignored', 'Processed', 'Failed', 'Aborted', 'Seeding'];

async function configureQueueCleaner(): Promise<void> {
  const res = await admin.queueCleaner.updateConfig({
    ...baselineQc,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ignoredDownloads: [],
    processNoContentId: false,
    downloadingMetadataMaxStrikes: 0,
    failedImport: { ...(baselineQc.failedImport as Record<string, unknown>), maxStrikes: 0 },
    errored: { ...(baselineQc.errored as Record<string, unknown>), maxStrikes: 0 },
  });
  expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
}

async function addStallRule(): Promise<void> {
  const res = await admin.queueCleaner.createRule('stall', {
    name: `ll-status-stall-${Date.now()}`,
    enabled: true,
    maxStrikes: 3,
    privacyType: 'Both',
    contentType: 'All',
    minimumProgress: null,
    maxCompletionPercentage: 20,
    deletePrivateTorrentsFromClient: false,
    changeCategory: false,
    resetStrikesOnProgress: false,
  });
  const body = await res.text();
  expect(res.status, body).toBe(201);
  ruleIds.push((JSON.parse(body) as { id: string }).id);
}

test.describe.serial('Queue Cleaner: LazyLibrarian statuses', () => {
  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();
    await setupQueueCheckEnvironment(admin, {
      clientName: `qbit-ll-statuses-${Date.now()}`,
      instances: [],
    });
  });

  test.afterEach(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      async () => {
        for (const id of ruleIds.splice(0)) {
          const res = await admin.queueCleaner.deleteRule('stall', id);
          expect([200, 204, 404]).toContain(res.status);
        }
      },
      async () => {
        for (const id of instanceIds.splice(0)) {
          const res = await admin.arr.deleteInstance('lazylibrarian', id);
          expect([200, 204, 404]).toContain(res.status);
        }
      },
      async () => {
        const strikes = (await (await admin.strikes.list({ pageSize: 200 })).json()).items ?? [];
        for (const item of strikes as Array<{ title: string; downloadItemId: string }>) {
          if (item.title.includes('-status-')) {
            await admin.strikes.delete(item.downloadItemId);
          }
        }
      },
      async () => {
        const res = await admin.queueCleaner.updateConfig(baselineQc);
        expect(res.ok, `restore queue cleaner config: ${res.status}`).toBe(true);
      },
    ]);
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [() => cleanupQueueCheckEnvironment(admin)]);
  });

  test('removes the Snatched row while every other status stays', async ({ mocks }) => {
    test.setTimeout(120_000);
    const suffix = Date.now().toString(36);
    const snatched: RowCase = {
      status: 'Snatched',
      bookId: `snatched-book-${suffix}`,
      hash: uniqueHash(),
      title: `snatched-status-${suffix}`,
    };
    const controls: RowCase[] = OTHER_STATUSES.map((status) => ({
      status,
      bookId: `${status.toLowerCase()}-book-${suffix}`,
      hash: uniqueHash(),
      title: `${status.toLowerCase()}-status-${suffix}`,
    }));
    const allRows = [snatched, ...controls];

    await configureQueueCleaner();
    await addStallRule();

    const rows = allRows.map(historyRow);
    await stubLazyLibrarian(mocks.arr, rows);
    await stubQbitMock(
      mocks.downloadClient,
      allRows.map((row) => ({
        hash: row.hash,
        name: row.title,
        progress: 0.1,
        state: 'stalledDL',
        size: 100_000,
        downloaded: 10_000,
      })),
    );
    await mocks.downloadClient.stub({
      request: { method: 'POST', urlPath: '/api/v2/torrents/delete' },
      response: { status: 200, body: '' },
    });

    const created = await admin.arr.createInstance('lazylibrarian', {
      name: `ll-statuses-${suffix}`,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: `ll-statuses-key-${suffix}`,
      version: 1,
      enabled: true,
    });
    const createdBody = await created.text();
    expect(created.status, createdBody).toBeLessThan(300);
    instanceIds.push((JSON.parse(createdBody) as { id: string }).id);

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }

    await expect
      .poll(async () => (await eventsFor(admin, 'QueueItemDeleted', snatched.hash)).length, {
        message: 'the Snatched row was not removed',
        timeout: 30_000,
        intervals: [500],
      })
      .toBe(1);
    await expect
      .poll(
        async () => {
          const requests = await mocks.arr.findRequests({ method: 'GET', urlPath: '/api' });
          return requests.filter((request) => paramOf(request, 'cmd') === 'queueBook').length;
        },
        { message: 'the Snatched row was not reset in LazyLibrarian', timeout: 30_000, intervals: [500] },
      )
      .toBe(1);

    const deleteRequests = await mocks.downloadClient.findRequests({
      method: 'POST',
      urlPath: '/api/v2/torrents/delete',
    });
    const deletedHashes = deleteRequests
      .flatMap((request) => (new URLSearchParams(request.body ?? '').get('hashes') ?? '').split('|'))
      .filter(Boolean)
      .map((hash) => hash.toLowerCase());
    expect(deletedHashes).toContain(snatched.hash.toLowerCase());
    for (const control of controls) {
      expect(deletedHashes, `${control.status} row was deleted from the client`).not.toContain(
        control.hash.toLowerCase(),
      );
      expect(
        await eventsFor(admin, 'QueueItemDeleted', control.hash),
        `${control.status} row recorded a removal event`,
      ).toHaveLength(0);
    }

    const resetBooks = (await mocks.arr.findRequests({ method: 'GET', urlPath: '/api' }))
      .filter((request) => paramOf(request, 'cmd') === 'queueBook')
      .map((request) => paramOf(request, 'id'));
    expect(resetBooks).toEqual([snatched.bookId]);
  });
});
