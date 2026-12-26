import { test, expect } from '@playwright/test';
import { join, resolve } from 'node:path';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  updateDownloadCleanerConfig,
  getDownloadCleanerConfig,
  createSeedingRule,
  deleteSeedingRule,
  getGeneralConfig,
  updateGeneralConfig,
  triggerJob,
} from '../helpers/app-api';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { buildFolderTorrent, GeneratedTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { farFutureCron } from '../helpers/test-config';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const SLUG = 'qbittorrent-ignored-downloads';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const CATEGORY = 'ignore-guard';
const DEAD_ANNOUNCE = 'http://tracker.invalid/announce';

const qbit = new QBittorrentDriver();

interface CleanerConfigSnapshot {
  enabled: boolean;
  cronExpression: string;
  useAdvancedScheduling: boolean;
  ignoredDownloads: string[];
}

test.describe.serial('Download Cleaner ignored downloads', () => {
  let token: string;
  let clientId: string;
  let ruleId: string | undefined;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  let previousGeneral: Record<string, unknown> | undefined;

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

    previousGeneral = await getGeneralConfig(token);
    await updateGeneralConfig(token, { ...previousGeneral, ignoredDownloads: [] });

    mkdirShared(HOST_SLUG);
    await qbit.ready();
    await qbit.clearAllTorrents();

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent ignored downloads e2e',
      typeName: qbit.typeName,
      host: qbit.cleanuparrHost,
      username: qbit.username ?? '',
      password: qbit.password ?? '',
    });
    expect(createRes.status).toBeGreaterThanOrEqual(200);
    expect(createRes.status).toBeLessThan(300);
    clientId = (await createRes.json()).id;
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
    if (previousCleaner) {
      await updateDownloadCleanerConfig(token, {
        enabled: true,
        cronExpression: farFutureCron(),
        useAdvancedScheduling: true,
        ignoredDownloads: [],
      }).catch(() => {});
    }
    if (previousGeneral) {
      await updateGeneralConfig(token, { ...previousGeneral, ignoredDownloads: [] }).catch(() => {});
    }
  });

  test.afterAll(async () => {
    await qbit.clearAllTorrents().catch(() => {});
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
    if (previousGeneral) {
      await updateGeneralConfig(token, previousGeneral).catch(() => {});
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

  test('keeps torrents ignored by either the Download Cleaner list or the General list', async () => {
    test.setTimeout(120_000);

    const ruleRes = await createSeedingRule(token, clientId, {
      name: 'ignored downloads control rule',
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

    const keepCleaner = await addSeeding('ignored-cleaner');
    const keepGeneral = await addSeeding('ignored-general');
    const control = await addSeeding('ignored-control');

    await updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: farFutureCron(),
      useAdvancedScheduling: true,
      ignoredDownloads: [keepCleaner.infoHash],
    });
    await updateGeneralConfig(token, {
      ...(previousGeneral as Record<string, unknown>),
      ignoredDownloads: [keepGeneral.infoHash],
    });
    expect((await (await getDownloadCleanerConfig(token)).json()).ignoredDownloads).toEqual([keepCleaner.infoHash]);
    expect((await getGeneralConfig(token)).ignoredDownloads).toEqual([keepGeneral.infoHash]);

    const trig = await triggerJob(token, 'DownloadCleaner');
    expect(trig.ok, `triggerJob: ${trig.status}`).toBe(true);
    await expect
      .poll(() => isPresent(control.infoHash), {
        message: 'the non-ignored control torrent survived the cleanup cycle',
        timeout: 45_000,
        intervals: [500],
      })
      .toBe(false);

    expect(await isPresent(keepCleaner.infoHash), 'the Download Cleaner ignored torrent was removed').toBe(true);
    expect(await isPresent(keepGeneral.infoHash), 'the General ignored torrent was removed').toBe(true);
  });
});
