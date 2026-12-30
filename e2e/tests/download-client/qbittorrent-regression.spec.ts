import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { applyArrDefaults, arrQueueDeleteStub, arrRawQueueStub } from '../helpers/mocks/arr-stubs';
import type { Mapping } from '../helpers/mocks/wiremock-client';
import {
  cleanupQueueCheckEnvironment,
  configureQuietQueueCleaner,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubArrQueue,
  stubQbitMock,
  uniqueHash,
} from '../helpers/queue-check';
import { appLogsSince } from '../helpers/test-lifecycle';

let token: string;
let admin: CleanuparrApi;
let baseline: Record<string, unknown>;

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

    await configureQuietQueueCleaner(admin, { ignoredDownloads: [] });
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

  test('a queued download with no ignore entries does not request trackers', async ({ mocks }) => {
    const hash = uniqueHash();

    await stubArrQueue(mocks, [
      { id: 7721, title: 'qbit-no-trackers', downloadId: hash, seriesId: 1, episodeId: 4 },
    ]);
    await stubQbitMock(mocks.downloadClient, [
      {
        hash,
        name: 'qbit-no-trackers',
        progress: 0.5,
        files: [{ name: 'video.mkv', priority: 0 }],
      },
    ]);

    await configureQuietQueueCleaner(admin, { ignoredDownloads: [] });
    await runJob(token, 'QueueCleaner');

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7721), {
        message: 'the download was never removed',
        timeout: 30_000,
      })
      .toBe(true);
    expect(await mocks.downloadClient.findRequests({ method: 'GET', urlPath: '/api/v2/torrents/trackers' })).toHaveLength(0);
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
        queryParameters: { hash: { equalTo: hash } },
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

    await configureQuietQueueCleaner(admin, { ignoredDownloads: ['unrelated.example'] });
    await runJob(token, 'QueueCleaner');

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7711), {
        message: 'the torrent with the malformed tracker URL was never removed',
        timeout: 30_000,
      })
      .toBe(true);
    expect(await queueDeletes(mocks.arr)).toHaveLength(1);
  });
});
