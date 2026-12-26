import { test, expect } from '@playwright/test';
import { linkSync } from 'node:fs';
import { join, resolve } from 'node:path';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  updateDownloadCleanerConfig,
  getDownloadCleanerConfig,
  updateUnlinkedConfig,
  triggerJob,
} from '../helpers/app-api';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { buildFolderTorrent, chmodIgnoringEPERM, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { farFutureCron } from '../helpers/test-config';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const SLUG = 'qbittorrent-unlinked-ignored';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const HOST_IGNORED_ROOT = join(HOST_SLUG, 'ignored-root');
const APP_SLUG = `/e2e-downloads/qbittorrent/${SLUG}`;
const APP_IGNORED_ROOT = `${APP_SLUG}/ignored-root`;
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const CATEGORY = 'unlinked-ignored';
const TARGET_CATEGORY = 'cleanuparr-unlinked';
const DEAD_ANNOUNCE = 'http://tracker.invalid/announce';

const qbit = new QBittorrentDriver();

interface CleanerConfigSnapshot {
  enabled: boolean;
  cronExpression: string;
  useAdvancedScheduling: boolean;
  ignoredDownloads: string[];
}

test.describe.serial('Unlinked downloads ignored root dirs', () => {
  let token: string;
  let clientId: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;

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

    mkdirShared(HOST_IGNORED_ROOT);
    await qbit.ready();
    await qbit.clearAllTorrents();

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent unlinked ignored root e2e',
      typeName: qbit.typeName,
      host: qbit.cleanuparrHost,
      username: qbit.username ?? '',
      password: qbit.password ?? '',
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: '/e2e-downloads/qbittorrent',
    });
    expect(createRes.status).toBeGreaterThanOrEqual(200);
    expect(createRes.status).toBeLessThan(300);
    clientId = (await createRes.json()).id;
  });

  test.beforeEach(async () => {
    await qbit.clearAllTorrents();
    resetDirectory(HOST_SLUG);
    mkdirShared(HOST_SLUG);
    mkdirShared(HOST_IGNORED_ROOT);
    chmodIgnoringEPERM(HOST_SLUG, 0o777);
    chmodIgnoringEPERM(HOST_IGNORED_ROOT, 0o777);
  });

  test.afterEach(async () => {
    await qbit.clearAllTorrents().catch(() => {});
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
  });

  async function addSeeding(
    hostSavePath: string,
    clientSavePath: string,
    name: string,
  ): Promise<{ infoHash: string; contentPath: string }> {
    const fx = buildFolderTorrent(hostSavePath, name, 32_768, DEAD_ANNOUNCE);
    await qbit.addSeedingTorrent({
      metainfo: fx.metainfo,
      savePath: clientSavePath,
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

  test('ignoredRootDirs moves a hardlinked torrent whose links sit inside the ignored root', async () => {
    test.setTimeout(120_000);

    const insideRoot = join(HOST_IGNORED_ROOT, 'inside');
    mkdirShared(insideRoot);
    const inside = await addSeeding(
      insideRoot,
      `${CLIENT_SAVE_PATH}/ignored-root/inside`,
      'inside-torrent',
    );
    linkSync(join(inside.contentPath, 'data.bin'), join(HOST_IGNORED_ROOT, 'cross-link.bin'));

    const outsideRoot = join(HOST_SLUG, 'outside');
    mkdirShared(outsideRoot);
    const outside = await addSeeding(outsideRoot, `${CLIENT_SAVE_PATH}/outside`, 'outside-torrent');
    linkSync(join(outside.contentPath, 'data.bin'), join(outsideRoot, 'outside-link.bin'));

    const unlinkedRes = await updateUnlinkedConfig(token, clientId, {
      enabled: true,
      targetCategory: TARGET_CATEGORY,
      useTag: false,
      recheckHardLinksBeforeCleanup: false,
      ignoredRootDirs: [APP_IGNORED_ROOT],
      categories: [CATEGORY],
    });
    expect(unlinkedRes.ok, `updateUnlinkedConfig: ${unlinkedRes.status}`).toBe(true);

    const trig = await triggerJob(token, 'DownloadCleaner');
    expect(trig.ok, `triggerJob: ${trig.status}`).toBe(true);

    await expect
      .poll(() => qbit.getTorrentCategory(inside.infoHash), {
        message: 'the torrent hardlinked inside the ignored root was not moved',
        timeout: 45_000,
        intervals: [500],
      })
      .toBe(TARGET_CATEGORY);

    expect(await qbit.getTorrentCategory(outside.infoHash), 'the hardlinked torrent outside the ignored root moved').toBe(
      CATEGORY,
    );
  });
});
