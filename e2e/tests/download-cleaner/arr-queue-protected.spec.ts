import { test, expect } from '@playwright/test';
import { join } from 'node:path';
import {
  createArrInstance,
  deleteArrInstance,
  loginAndGetToken,
  runJob,
} from '../helpers/app-api';
import {
  CleanerConfigSnapshot,
  DEAD_ANNOUNCE,
  HOST_DOWNLOADS,
  addSeedingRule,
  addSeedingTorrent,
  clearDownloadClients,
  createCleanerQBitClient,
  deleteClient,
  deleteRule,
  enableDownloadCleaner,
  isTorrentPresent,
  prepareQBit,
  requireOk,
  resetQBitWorkspace,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { ArrStubs } from '../helpers/mocks';
import { WireMockClient } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';

const SLUG = 'qbittorrent-arr-queue';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const CATEGORY = 'arr-queue-guard';

const qbit = new QBittorrentDriver();

test.describe.serial('Download Cleaner keeps arr queue downloads', () => {
  let token: string;
  let clientId: string;
  let arrInstanceId: string | undefined;
  let ruleId: string | undefined;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  const arr = new WireMockClient(TEST_CONFIG.mocks.arrAdminUrl);

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);

    const sonarrConfigRes = await fetch(`${TEST_CONFIG.appUrl}/api/configuration/sonarr`, {
      headers: { Authorization: `Bearer ${token}` },
    });
    if (sonarrConfigRes.ok) {
      const sonarrConfig = (await sonarrConfigRes.json()) as { instances?: Array<{ id: string }> };
      for (const instance of sonarrConfig.instances ?? []) {
        await requireOk(deleteArrInstance(token, 'sonarr', instance.id), 'deleteArrInstance', true);
      }
    }

    await arr.resetMappings();
    await arr.stub(ArrStubs.arrHealthStub());

    await prepareQBit(qbit, HOST_SLUG);
    clientId = await createCleanerQBitClient(token, qbit, 'qBittorrent arr queue guard e2e');

    const arrRes = await createArrInstance(token, 'sonarr', {
      name: 'sonarr arr queue guard e2e',
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'e2e-arr-key',
      version: 3,
    });
    expect(arrRes.status, `createArrInstance: ${arrRes.status}`).toBeLessThan(300);
    arrInstanceId = (await arrRes.json()).id as string;
  });

  test.beforeEach(async () => {
    await resetQBitWorkspace(qbit, HOST_SLUG);
  });

  test.afterEach(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => deleteRule(token, ruleId),
    ]);
    ruleId = undefined;
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => arr.resetMappings(),
      () =>
        arrInstanceId
          ? requireOk(deleteArrInstance(token, 'sonarr', arrInstanceId), 'deleteArrInstance', true)
          : Promise.resolve(),
      () => deleteClient(token, clientId),
      () => restoreDownloadCleaner(token, previousCleaner),
    ]);
  });

  async function addTorrent(name: string) {
    return addSeedingTorrent(qbit, {
      hostSavePath: HOST_SLUG,
      clientSavePath: CLIENT_SAVE_PATH,
      name,
      category: CATEGORY,
      announce: DEAD_ANNOUNCE,
    });
  }

  test('keeps a torrent an arr queue still lists while removing a control', async () => {
    test.setTimeout(120_000);

    ruleId = await addSeedingRule(token, clientId, {
      name: 'arr queue control rule',
      categories: [CATEGORY],
      maxSeedTime: 0,
    });

    const keep = await addTorrent('arr-queue-keep');
    const control = await addTorrent('arr-queue-control');

    const queueStub = ArrStubs.arrQueueStub([
      {
        id: 7001,
        title: 'arr-queue-keep',
        status: 'downloading',
        trackedDownloadStatus: 'ok',
        trackedDownloadState: 'downloading',
        downloadId: keep.infoHash,
        protocol: 'torrent',
      },
    ]);
    queueStub.priority = 1;
    await arr.stub(queueStub);

    await runJob(token, 'DownloadCleaner');

    expect(await isTorrentPresent(qbit, control.infoHash), 'the torrent absent from the arr queue survived').toBe(false);
    expect(await isTorrentPresent(qbit, keep.infoHash), 'the torrent still in the arr queue was removed').toBe(true);
  });

  test('keeps a torrent a Radarr queue lists while removing a control', async () => {
    test.setTimeout(120_000);

    const radarrApiKey = 'e2e-radarr-arr-queue-key';
    const radarrRes = await createArrInstance(token, 'radarr', {
      name: 'radarr arr queue guard e2e',
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: radarrApiKey,
      version: 3,
    });
    expect(radarrRes.status, `createArrInstance(radarr): ${radarrRes.status}`).toBeLessThan(300);
    const radarrInstanceId = (await radarrRes.json()).id as string;

    try {
      ruleId = await addSeedingRule(token, clientId, {
        name: 'arr queue radarr control rule',
        categories: [CATEGORY],
        maxSeedTime: 0,
      });

      const keep = await addTorrent('arr-queue-radarr-keep');
      const control = await addTorrent('arr-queue-radarr-control');

      await arr.resetMappings();
      const radarrQueueStub = ArrStubs.arrQueueStub([
        {
          id: 7002,
          title: 'arr-queue-radarr-keep',
          status: 'downloading',
          trackedDownloadStatus: 'ok',
          trackedDownloadState: 'downloading',
          downloadId: keep.infoHash,
          protocol: 'torrent',
        },
      ]);
      radarrQueueStub.priority = 1;
      radarrQueueStub.request.headers = { 'X-Api-Key': { equalTo: radarrApiKey } };
      const sonarrEmptyQueueStub = ArrStubs.arrQueueStub([]);
      sonarrEmptyQueueStub.priority = 2;
      await arr.stubMany([ArrStubs.arrHealthStub(), radarrQueueStub, sonarrEmptyQueueStub]);

      await runJob(token, 'DownloadCleaner');

      expect(await isTorrentPresent(qbit, control.infoHash), 'the torrent absent from the Radarr queue survived').toBe(false);
      expect(await isTorrentPresent(qbit, keep.infoHash), 'the torrent still in the Radarr queue was removed').toBe(true);
    } finally {
      await requireOk(deleteArrInstance(token, 'radarr', radarrInstanceId), 'deleteArrInstance', true);
    }
  });
});
