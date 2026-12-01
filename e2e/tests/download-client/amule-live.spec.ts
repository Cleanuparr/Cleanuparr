import { test, expect, TEST_CONFIG } from '../fixtures/base';
import type { CleanuparrApi } from '../fixtures/base';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { ArrStubs } from '../helpers/mocks';
import type { MockServers } from '../helpers/mocks/wiremock-client';
import { AmuleDriver } from '../helpers/torrent-clients/amule';

/**
 * Live aMule coverage: a real aMule container, kept offline, driving Cleanuparr's QueueCleaner.
 *
 * An ed2k link added to the offline daemon has no sources and moves no data, so it is stalled.
 * The *arrs reach aMule through a bridge that reports the file hash in one of three forms, so
 * the same stall check runs against a queue that names each download by a different form.
 *
 * QueueCleaner removes the item through the *arr (DELETE /api/v3/queue/{id}?removeFromClient=true).
 * Sonarr is a wiremock here, so removal is verified through its request journal, as in sabnzbd-live.
 */

const MAX_STRIKES = 3;
const SERIES_ID = 1;
const EPISODE_ID = 2;
const POLL_TIMEOUT_MS = 30_000;

const amule = new AmuleDriver();

interface QueueItem {
  id: number;
  downloadId: string;
  title: string;
}

async function stubArrQueue(mocks: MockServers, items: QueueItem[]): Promise<void> {
  await ArrStubs.applyArrDefaults(mocks.arr);
  await mocks.arr.stub(
    ArrStubs.arrRawQueueStub(
      JSON.stringify({
        page: 1,
        pageSize: 50,
        totalRecords: items.length,
        records: items.map((item) => ({
          id: item.id,
          // Without a content id the Queue Cleaner skips the item before any check runs.
          seriesId: SERIES_ID,
          episodeId: EPISODE_ID,
          title: item.title,
          status: 'downloading',
          trackedDownloadStatus: 'ok',
          trackedDownloadState: 'downloading',
          downloadId: item.downloadId,
          protocol: 'torrent',
          size: 1_048_576,
          sizeleft: 1_048_576,
        })),
      }),
    ),
  );
}

async function queueGetCount(mocks: MockServers): Promise<number> {
  return (await mocks.arr.findRequests({ method: 'GET', urlPath: '/api/v3/queue' })).length;
}

/** Triggers one run and waits until it queries the *arr queue. */
async function runQueueCleaner(api: CleanuparrApi, mocks: MockServers): Promise<void> {
  const before = await queueGetCount(mocks);
  expect((await api.jobs.trigger('QueueCleaner')).status).toBeLessThan(300);

  await expect
    .poll(() => queueGetCount(mocks), { message: 'QueueCleaner never queried the *arr queue', timeout: 60_000 })
    .toBeGreaterThan(before);
}

async function listStrikes(api: CleanuparrApi): Promise<Array<{ itemHash?: string; strikeCount?: number }>> {
  const res = await api.events.list({ eventType: 'StalledStrike', page: 1, pageSize: 500 });
  expect(res.status, 'events query failed').toBe(200);

  const body: { items?: Array<{ itemHash?: string; strikeCount?: number }> } = await res.json();
  return body.items ?? [];
}

/** The strike that reaches the limit is what triggers the removal, so it is the proof the stall rule fired. */
async function hasLimitStrike(api: CleanuparrApi, downloadId: string): Promise<boolean> {
  return (await listStrikes(api)).some(
    (e) => (e.itemHash ?? '').toLowerCase() === downloadId.toLowerCase() && e.strikeCount === MAX_STRIKES,
  );
}

async function queueDeletes(mocks: MockServers, queueId: number): Promise<Array<{ url: string }>> {
  return mocks.arr.findRequests({ method: 'DELETE', urlPattern: `/api/v3/queue/${queueId}.*` });
}

test.describe.serial('aMule live: download client + QueueCleaner', () => {
  let clientId: string;
  let arrInstanceId: string;
  let ruleId: string;
  let savedQueueCleanerConfig: Record<string, unknown>;

  test.beforeAll(async () => {
    await amule.ready();
    await amule.clearAll();
  });

  test.beforeEach(async ({ api }) => {
    const created = await api.downloadClient.create(
      buildDownloadClientPayload('amule', {
        name: `amule-live-${Date.now()}`,
        host: amule.cleanuparrHost,
        password: amule.password,
      }),
    );
    const createdBody = await created.text();
    expect(created.status, createdBody).toBeLessThan(300);
    clientId = JSON.parse(createdBody).id;

    const arr = await api.arr.createInstance('sonarr', {
      name: `sonarr-amule-${Date.now()}`,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'k',
      version: 3,
      enabled: true,
    });
    const arrBody = await arr.text();
    expect(arr.status, arrBody).toBeLessThan(300);
    arrInstanceId = JSON.parse(arrBody).id;

    savedQueueCleanerConfig = await api.queueCleaner.getJsonConfig();

    const rule = await api.queueCleaner.createRule('stall', {
      name: `amule-stall-${Date.now()}`,
      enabled: true,
      maxStrikes: MAX_STRIKES,
      privacyType: 'Both',
      minCompletionPercentage: 0,
      maxCompletionPercentage: 100,
      deletePrivateTorrentsFromClient: true,
      changeCategory: false,
      resetStrikesOnProgress: true,
      minimumProgress: null,
    });
    const ruleBody = await rule.text();
    expect(rule.status, ruleBody).toBeLessThan(300);
    ruleId = JSON.parse(ruleBody).id;
  });

  test.afterEach(async ({ api }) => {
    await api.queueCleaner.deleteRule('stall', ruleId).catch(() => undefined);
    await api.queueCleaner.updateConfig(savedQueueCleanerConfig).catch(() => undefined);
    await api.arr.deleteInstance('sonarr', arrInstanceId).catch(() => undefined);
    await api.downloadClient.delete(clientId).catch(() => undefined);
    await api.general.purgeStrikes().catch(() => undefined);
    await amule.clearAll().catch(() => undefined);
  });

  test('stalled downloads are removed from the arr queue whichever id form the bridge reports', async ({ api, mocks }) => {
    test.setTimeout(240_000);

    const hashes = [amule.randomHash(), amule.randomHash(), amule.randomHash()];
    for (const [index, hash] of hashes.entries()) {
      await amule.addEd2kLink({ hash, name: `Stalled.Show.S01E0${index + 1}.mkv` });
      await amule.waitForDownload(hash);
    }

    const items: QueueItem[] = [
      { id: 8001, downloadId: amule.hashId(hashes[0]), title: 'raw-hash' },
      { id: 8002, downloadId: amule.paddedHashId(hashes[1]), title: 'padded-hash' },
      { id: 8003, downloadId: amule.sha1Id(hashes[2]), title: 'sha1-hash' },
    ];
    await stubArrQueue(mocks, items);

    for (let run = 0; run < MAX_STRIKES; run++) {
      await runQueueCleaner(api, mocks);
    }

    for (const item of items) {
      await expect
        .poll(async () => (await queueDeletes(mocks, item.id)).length, {
          message: `no arr queue DELETE for ${item.title}`,
          timeout: POLL_TIMEOUT_MS,
        })
        .toBeGreaterThan(0);

      const [deleteCall] = await queueDeletes(mocks, item.id);
      expect(deleteCall.url, `${item.title} must be removed from the client through the arr`).toContain('removeFromClient=true');

      await expect
        .poll(() => hasLimitStrike(api, item.downloadId), {
          message: `no StalledStrike event at the limit for ${item.title}`,
          timeout: POLL_TIMEOUT_MS,
        })
        .toBe(true);
    }
  });

  test('a paused download is left alone', async ({ api, mocks }) => {
    test.setTimeout(240_000);

    const hash = amule.randomHash();
    await amule.addEd2kLink({ hash, name: 'Paused.Show.S01E01.mkv' });
    await amule.waitForDownload(hash);
    await amule.pause(hash);
    await expect.poll(async () => (await amule.findDownload(hash))?.status).toBe('paused');

    const controlHash = amule.randomHash();
    await amule.addEd2kLink({ hash: controlHash, name: 'Control.Show.S01E02.mkv' });
    await amule.waitForDownload(controlHash);

    await stubArrQueue(mocks, [
      { id: 8004, downloadId: amule.hashId(hash), title: 'paused' },
      { id: 8005, downloadId: amule.hashId(controlHash), title: 'control' },
    ]);

    for (let run = 0; run < MAX_STRIKES; run++) {
      await runQueueCleaner(api, mocks);
    }

    // The stalled control reaching the limit proves the runs processed the whole queue.
    await expect
      .poll(() => hasLimitStrike(api, amule.hashId(controlHash)), {
        message: 'the stalled control download was never struck to the limit',
        timeout: POLL_TIMEOUT_MS,
      })
      .toBe(true);

    // The control's removal proves the removal consumer drained up to it.
    await expect
      .poll(async () => (await queueDeletes(mocks, 8005)).length, {
        message: 'no arr queue DELETE for the control download',
        timeout: POLL_TIMEOUT_MS,
      })
      .toBeGreaterThan(0);

    expect(
      (await listStrikes(api)).filter((e) => (e.itemHash ?? '').toLowerCase() === amule.hashId(hash)),
      'a paused download must not be struck',
    ).toHaveLength(0);
    expect((await queueDeletes(mocks, 8004)).length, 'a paused download must not be removed').toBe(0);
    expect(await amule.findDownload(hash), 'the paused download must still be in aMule').toBeDefined();
  });
});
