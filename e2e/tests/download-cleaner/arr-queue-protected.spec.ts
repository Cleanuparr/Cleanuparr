import { test, expect } from '@playwright/test';
import { join, resolve } from 'node:path';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  createArrInstance,
  deleteArrInstance,
  updateDownloadCleanerConfig,
  getDownloadCleanerConfig,
  createSeedingRule,
  deleteSeedingRule,
  triggerJob,
} from '../helpers/app-api';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { buildFolderTorrent, GeneratedTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { ArrStubs } from '../helpers/mocks';
import { WireMockClient } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';
import { farFutureCron } from '../helpers/test-config';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const SLUG = 'qbittorrent-arr-queue';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const CATEGORY = 'arr-queue-guard';
const DEAD_ANNOUNCE = 'http://tracker.invalid/announce';

const qbit = new QBittorrentDriver();

interface CleanerConfigSnapshot {
  enabled: boolean;
  cronExpression: string;
  useAdvancedScheduling: boolean;
  ignoredDownloads: string[];
}

test.describe.serial('Download Cleaner keeps arr queue downloads', () => {
  let token: string;
  let clientId: string;
  let arrInstanceId: string;
  let ruleId: string | undefined;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  const arr = new WireMockClient(TEST_CONFIG.mocks.arrAdminUrl);

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();
    for (const client of await listDownloadClients(token)) {
      await deleteDownloadClient(token, client.id);
    }

    const current = await (await getDownloadCleanerConfig(token)).json();
    previousCleaner = {
      enabled: current.enabled,
      cronExpression: current.cronExpression || '0 0 * * * ?',
      useAdvancedScheduling: current.useAdvancedScheduling ?? false,
      ignoredDownloads: current.ignoredDownloads ?? [],
    };
    await updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: farFutureCron(),
      useAdvancedScheduling: true,
      ignoredDownloads: [],
    });

    const sonarrConfigRes = await fetch(`${TEST_CONFIG.appUrl}/api/configuration/sonarr`, {
      headers: { Authorization: `Bearer ${token}` },
    });
    if (sonarrConfigRes.ok) {
      const sonarrConfig = (await sonarrConfigRes.json()) as { instances?: Array<{ id: string }> };
      for (const instance of sonarrConfig.instances ?? []) {
        await deleteArrInstance(token, 'sonarr', instance.id);
      }
    }

    await arr.resetMappings();
    await arr.stub(ArrStubs.arrHealthStub());

    mkdirShared(HOST_SLUG);
    await qbit.ready();
    await qbit.clearAllTorrents();

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent arr queue guard e2e',
      typeName: qbit.typeName,
      host: qbit.cleanuparrHost,
      username: qbit.username ?? '',
      password: qbit.password ?? '',
    });
    expect(createRes.status).toBeGreaterThanOrEqual(200);
    expect(createRes.status).toBeLessThan(300);
    clientId = (await createRes.json()).id;

    const arrRes = await createArrInstance(token, 'sonarr', {
      name: 'sonarr arr queue guard e2e',
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'e2e-arr-key',
      version: 3,
    });
    expect(arrRes.status).toBeGreaterThanOrEqual(200);
    expect(arrRes.status).toBeLessThan(300);
    arrInstanceId = (await arrRes.json()).id;
  });

  test.beforeEach(async () => {
    await qbit.clearAllTorrents();
    resetDirectory(HOST_SLUG);
    mkdirShared(HOST_SLUG);
  });

  test.afterEach(async () => {
    await qbit.clearAllTorrents().catch(() => {});
    if (ruleId) {
      await deleteSeedingRule(token, ruleId).catch(() => {});
      ruleId = undefined;
    }
  });

  test.afterAll(async () => {
    await qbit.clearAllTorrents().catch(() => {});
    await arr.resetMappings().catch(() => {});
    if (arrInstanceId) {
      await deleteArrInstance(token, 'sonarr', arrInstanceId).catch(() => {});
    }
    if (clientId) {
      await deleteDownloadClient(token, clientId).catch(() => {});
    }
    if (previousCleaner) {
      await updateDownloadCleanerConfig(token, {
        enabled: previousCleaner.enabled,
        cronExpression: previousCleaner.cronExpression,
        useAdvancedScheduling: previousCleaner.useAdvancedScheduling,
        ignoredDownloads: previousCleaner.ignoredDownloads,
      }).catch(() => {});
    }
  });

  async function addSeeding(name: string): Promise<GeneratedTorrent> {
    const fx = buildFolderTorrent(HOST_SLUG, name, 32_768, DEAD_ANNOUNCE);
    await qbit.addSeedingTorrent({
      metainfo: fx.metainfo,
      savePath: CLIENT_SAVE_PATH,
      category: CATEGORY,
      infoHash: fx.infoHash,
    });
    await expect
      .poll(() => qbit.getState(fx.infoHash), {
        message: `${name} never started seeding`,
        timeout: 30_000,
        intervals: [500],
      })
      .toMatch(/^(uploading|stalledUP|forcedUP)$/);
    return fx;
  }

  async function isPresent(infoHash: string): Promise<boolean> {
    const want = infoHash.toLowerCase();
    return (await qbit.listTorrents()).some((t) => t.hash.toLowerCase() === want);
  }

  test('keeps a torrent an arr queue still lists while removing a control', async () => {
    test.setTimeout(120_000);

    const ruleRes = await createSeedingRule(token, clientId, {
      name: 'arr queue control rule',
      categories: [CATEGORY],
      trackerPatterns: [],
      tagsAny: [],
      tagsAll: [],
      privacyType: 'Both',
      maxRatio: -1,
      minSeedTime: 0,
      maxSeedTime: 0,
      minSeeders: 0,
      maxInactiveDays: -1,
      action: 'Delete',
      deleteSourceFiles: true,
    });
    expect(ruleRes.status).toBe(201);
    ruleId = (await ruleRes.json()).id as string;

    const keep = await addSeeding('arr-queue-keep');
    const control = await addSeeding('arr-queue-control');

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

    const trig = await triggerJob(token, 'DownloadCleaner');
    expect(trig.ok, `triggerJob: ${trig.status}`).toBe(true);
    await expect
      .poll(() => isPresent(control.infoHash), {
        message: 'the torrent absent from the arr queue survived the cleanup cycle',
        timeout: 45_000,
        intervals: [500],
      })
      .toBe(false);

    expect(await isPresent(keep.infoHash), 'the torrent still in the arr queue was removed').toBe(true);
  });
});
