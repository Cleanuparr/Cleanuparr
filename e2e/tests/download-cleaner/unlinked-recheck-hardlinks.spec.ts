import { test, expect } from '@playwright/test';
import { linkSync, rmSync } from 'node:fs';
import { join, resolve } from 'node:path';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  updateDownloadCleanerConfig,
  getDownloadCleanerConfig,
  createSeedingRule,
  triggerJob,
  updateUnlinkedConfig,
} from '../helpers/app-api';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { buildFolderTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const QBIT_DOWNLOADS = join(HOST_DOWNLOADS, 'qbittorrent');
const HARDLINK_DIR = join(QBIT_DOWNLOADS, 'hardlinks');
const CLIENT_DOWNLOADS = '/downloads';
const ANNOUNCE = 'http://127.0.0.1:6969/announce';
const CATEGORY = 'qb-recheck';
const MARKER = 'cleanuparr-unlinked';

const qbit = new QBittorrentDriver();

function sleep(ms: number): Promise<void> {
  return new Promise((r) => setTimeout(r, ms));
}

test.describe.serial('Unlinked recheck hardlinks before cleanup', () => {
  let token: string;
  let clientId: string | undefined;
  let previousCleaner: { enabled?: boolean; cronExpression?: string; useAdvancedScheduling?: boolean };

  async function addSeeding(suffix: string) {
    const fx = buildFolderTorrent(QBIT_DOWNLOADS, `recheck-${suffix}`, 32_768, ANNOUNCE);
    await qbit.addSeedingTorrent({ metainfo: fx.metainfo, savePath: CLIENT_DOWNLOADS, category: CATEGORY, infoHash: fx.infoHash });
    await expect
      .poll(() => qbit.getState(fx.infoHash), { message: 'torrent never started seeding', timeout: 30_000, intervals: [500] })
      .toMatch(/^(uploading|stalledUP|forcedUP)$/);
    return fx;
  }

  async function setRecheck(recheck: boolean): Promise<void> {
    const res = await updateUnlinkedConfig(token, clientId!, {
      enabled: true,
      targetCategory: MARKER,
      useTag: true,
      recheckHardLinksBeforeCleanup: recheck,
      ignoredRootDirs: [],
      categories: [CATEGORY],
    });
    expect(res.ok, `updateUnlinkedConfig: ${res.status}`).toBe(true);
  }

  async function runCleaner(): Promise<void> {
    const trig = await triggerJob(token, 'DownloadCleaner');
    expect(trig.ok, `triggerJob: ${trig.status}`).toBe(true);
    await sleep(10_000); // The job waits 10 s for the Arr queue sync.
  }

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();
    for (const c of await listDownloadClients(token)) {
      await deleteDownloadClient(token, c.id);
    }

    previousCleaner = await (await getDownloadCleanerConfig(token)).json();
    await updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: previousCleaner.cronExpression || '0 0 * * * ?',
      useAdvancedScheduling: previousCleaner.useAdvancedScheduling ?? false,
      ignoredDownloads: [],
    });

    mkdirShared(HOST_DOWNLOADS);
    resetDirectory(QBIT_DOWNLOADS);
    await qbit.ready();
    await qbit.clearAllTorrents();

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent recheck hardlinks e2e',
      typeName: qbit.typeName,
      host: qbit.cleanuparrHost,
      username: qbit.username ?? '',
      password: qbit.password ?? '',
      downloadDirectorySource: CLIENT_DOWNLOADS,
      downloadDirectoryTarget: '/e2e-downloads/qbittorrent',
    });
    expect(createRes.ok, `createDownloadClient: ${createRes.status}`).toBe(true);
    clientId = (await createRes.json()).id;

    // A maxSeedTime of 0 matches as soon as the torrent seeds.
    const ruleRes = await createSeedingRule(token, clientId!, {
      name: 'qbit recheck stop',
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
      action: 'Stop',
      deleteSourceFiles: false,
    });
    expect(ruleRes.status).toBe(201);
  });

  test.afterAll(async () => {
    await qbit.clearAllTorrents().catch(() => {});
    rmSync(HARDLINK_DIR, { recursive: true, force: true });
    if (clientId) {
      await deleteDownloadClient(token, clientId).catch(() => {});
    }
    await updateDownloadCleanerConfig(token, {
      enabled: previousCleaner.enabled ?? false,
      cronExpression: previousCleaner.cronExpression || '0 0 * * * ?',
      useAdvancedScheduling: previousCleaner.useAdvancedScheduling ?? false,
      ignoredDownloads: [],
    }).catch(() => {});
  });

  test.afterEach(async () => {
    await qbit.clearAllTorrents().catch(() => {});
    rmSync(HARDLINK_DIR, { recursive: true, force: true });
  });

  test('stops an unlinked torrent but keeps a marked torrent that has hardlinks again', async () => {
    test.setTimeout(180_000);

    const unlinked = await addSeeding('unlinked');
    const relinked = await addSeeding('relinked');
    await qbit.addTag(relinked.infoHash, MARKER);
    mkdirShared(HARDLINK_DIR);
    linkSync(join(relinked.contentPath, 'data.bin'), join(HARDLINK_DIR, 'data.bin'));
    await setRecheck(true);

    await runCleaner();

    await expect
      .poll(() => qbit.isStopped(unlinked.infoHash), {
        message: 'the unlinked torrent was not stopped',
        timeout: 60_000,
        intervals: [1_000],
      })
      .toBe(true);
    expect(await qbit.getTorrentTags(unlinked.infoHash)).toContain(MARKER);
    // The job may evaluate the relinked torrent after the unlinked one, so it must stay running for a while.
    for (let i = 0; i < 10; i++) {
      expect(await qbit.isStopped(relinked.infoHash), 'the relinked torrent was stopped').toBe(false);
      await new Promise((r) => setTimeout(r, 1_000));
    }
    expect(await qbit.getTorrentTags(relinked.infoHash)).toContain(MARKER);
  });

  test('stops the marked torrent with hardlinks when the recheck is off', async () => {
    test.setTimeout(180_000);

    const relinked = await addSeeding('recheck-off');
    await qbit.addTag(relinked.infoHash, MARKER);
    mkdirShared(HARDLINK_DIR);
    linkSync(join(relinked.contentPath, 'data.bin'), join(HARDLINK_DIR, 'data.bin'));
    await setRecheck(false);

    await runCleaner();

    await expect
      .poll(() => qbit.isStopped(relinked.infoHash), {
        message: 'the relinked torrent was not stopped with the recheck off',
        timeout: 60_000,
        intervals: [1_000],
      })
      .toBe(true);
  });
});
