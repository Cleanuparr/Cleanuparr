import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { applyArrDefaults, arrQueueDeleteStub, arrRawQueueStub } from '../helpers/mocks/arr-stubs';
import type { Mapping } from '../helpers/mocks/wiremock-client';
import {
  cleanupQueueCheckEnvironment,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubArrQueue,
  stubQbitMock,
  uniqueHash,
} from '../helpers/queue-check';
import { appLogsSince } from '../helpers/test-lifecycle';
import { farFutureCron } from '../fixtures/base';

let token: string;
let admin: CleanuparrApi;
let baseline: Record<string, unknown>;

async function setQueueCleaner(ignoredDownloads: string[]): Promise<void> {
  const res = await admin.queueCleaner.updateConfig({
    ...baseline,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ignoredDownloads,
    processNoContentId: false,
    downloadingMetadataMaxStrikes: 0,
    errored: { ...(baseline.errored as Record<string, unknown>), maxStrikes: 0 },
    failedImport: { ...(baseline.failedImport as Record<string, unknown>), maxStrikes: 0 },
  });
  expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
}

test.describe.serial('qBittorrent regressions', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baseline = await admin.queueCleaner.getJsonConfig();
    await setupQueueCheckEnvironment(admin, { clientName: `qbit-regression-${Date.now()}` });
  });

  test.afterEach(async () => {
    await admin.queueCleaner.updateConfig(baseline);
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baseline).catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
  });

  test('a null torrent list response does not stop the run', async ({ mocks }) => {
    const nullHash = uniqueHash();
    const controlHash = uniqueHash();
    const startedAt = new Date().toISOString();

    await stubQbitMock(mocks.downloadClient, [
      {
        hash: controlHash,
        name: 'qbit-null-control',
        progress: 0.5,
        files: [{ name: 'video.mkv', priority: 0 }],
      },
    ]);
    await mocks.downloadClient.stub({
      request: {
        method: 'GET',
        urlPath: '/api/v2/torrents/info',
        queryParameters: { hashes: { equalTo: nullHash } },
      },
      response: {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
        body: 'null',
      },
      priority: 1,
    });

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stub({
      ...arrRawQueueStub(
        JSON.stringify({
          page: 1,
          pageSize: 2,
          totalRecords: 2,
          records: [
            {
              id: 7701,
              downloadId: nullHash,
              seriesId: 1,
              episodeId: 1,
              title: 'qbit-null-list',
              status: 'downloading',
              trackedDownloadStatus: 'ok',
              trackedDownloadState: 'downloading',
              protocol: 'torrent',
              size: 1024,
              sizeleft: 512,
            },
            {
              id: 7702,
              downloadId: controlHash,
              seriesId: 1,
              episodeId: 2,
              title: 'qbit-null-control',
              status: 'downloading',
              trackedDownloadStatus: 'ok',
              trackedDownloadState: 'downloading',
              protocol: 'torrent',
              size: 1024,
              sizeleft: 512,
            },
          ],
        }),
      ),
      priority: 1,
    });
    await mocks.arr.stub({ ...arrQueueDeleteStub(), priority: 1 });

    await setQueueCleaner([]);
    await runJob(token, 'QueueCleaner');

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7702), {
        message: 'the control download was never removed after the null torrent list',
        timeout: 30_000,
      })
      .toBe(true);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 7701)).toBe(false);

    await expect.poll(() => appLogsSince(startedAt), { timeout: 15_000 }).toContain('item marked for removal');
    expect(appLogsSince(startedAt), 'the null torrent list must be treated as not found').not.toContain(
      'Error checking download',
    );
  });

  test('a malformed tracker URL next to pseudo trackers does not stop the run', async ({ mocks }) => {
    const hash = uniqueHash();

    await stubArrQueue(mocks, [
      { id: 7711, title: 'qbit-malformed-tracker', downloadId: hash, seriesId: 1, episodeId: 3 },
    ]);
    await stubQbitMock(mocks.downloadClient, [
      {
        hash,
        name: 'qbit-malformed-tracker',
        progress: 0.5,
        files: [{ name: 'video.mkv', priority: 0 }],
      },
    ]);

    const trackers: Mapping = {
      request: {
        method: 'GET',
        urlPath: '/api/v2/torrents/trackers',
        queryParameters: { hashes: { equalTo: hash } },
      },
      response: {
        status: 200,
        jsonBody: [
          { url: 'http://[bad', status: 4, num_peers: 0, num_seeds: 0, msg: 'tracker error' },
          { url: '** [DHT] **', status: 2, num_peers: 0, num_seeds: 0, msg: '' },
          { url: 'http://real.example/announce', status: 2, num_peers: 1, num_seeds: 1, msg: '' },
        ],
      },
      priority: 1,
    };
    await mocks.downloadClient.stub(trackers);

    await setQueueCleaner(['** [DHT] **', 'unrelated.example']);
    await runJob(token, 'QueueCleaner');

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7711), {
        message: 'the torrent with the malformed tracker URL was never removed',
        timeout: 30_000,
      })
      .toBe(true);
  });
});
