import { test, expect } from '@playwright/test';
import { existsSync, lstatSync, readFileSync, readdirSync, symlinkSync } from 'node:fs';
import { join, resolve } from 'node:path';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  updateDownloadCleanerConfig,
  getDownloadCleanerConfig,
  updateOrphanedFilesConfig,
  getGeneralConfig,
  updateGeneralConfig,
  triggerJob,
} from '../helpers/app-api';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { buildFolderTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared, writeFileShared } from '../helpers/shared-volume';
import { farFutureCron } from '../helpers/test-config';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const SLUG = 'qbittorrent-orphan-safety';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const HOST_ORPHANED_DIR = join(HOST_SLUG, 'orphaned');
const APP_SCAN_DIR = `/e2e-downloads/qbittorrent/${SLUG}`;
const APP_ORPHANED_DIR = `${APP_SCAN_DIR}/orphaned`;
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;

const qbit = new QBittorrentDriver();

interface CleanerConfigSnapshot {
  enabled: boolean;
  cronExpression: string;
  useAdvancedScheduling: boolean;
  ignoredDownloads: string[];
}

test.describe.serial('Orphaned files collision and symlink safety', () => {
  let token: string;
  let clientId: string;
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

    const general = await getGeneralConfig(token);
    previousGeneral = general;
    await updateGeneralConfig(token, { ...general, dryRun: false });

    mkdirShared(HOST_SLUG);
    await qbit.ready();
    await qbit.clearAllTorrents();

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent orphan safety e2e',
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

    const orphanedRes = await updateOrphanedFilesConfig(token, clientId, {
      enabled: true,
      scanDirectories: [APP_SCAN_DIR],
      orphanedDirectory: APP_ORPHANED_DIR,
      excludePatterns: [],
      minFileAgeHours: 0,
      purgeAfterHours: null,
    });
    expect(orphanedRes.ok, `updateOrphanedFilesConfig: ${orphanedRes.status}`).toBe(true);
  });

  test.beforeEach(async () => {
    await qbit.clearAllTorrents();
    resetDirectory(HOST_SLUG);
    mkdirShared(HOST_SLUG);
    mkdirShared(HOST_ORPHANED_DIR);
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
    if (previousGeneral) {
      await updateGeneralConfig(token, previousGeneral).catch(() => {});
    }
  });

  test('a name collision in the orphaned directory overwrites nothing', async () => {
    test.setTimeout(90_000);

    const existing = join(HOST_ORPHANED_DIR, 'collision.bin');
    const incoming = join(HOST_SLUG, 'collision.bin');
    writeFileShared(existing, 'existing');
    writeFileShared(incoming, 'incoming');

    const trig = await triggerJob(token, 'DownloadCleaner');
    expect(trig.ok, `triggerJob: ${trig.status}`).toBe(true);

    await expect
      .poll(() => readdirSync(HOST_ORPHANED_DIR).some((name) => name.startsWith('collision.bin_')), {
        message: 'the colliding orphan was never moved under a unique name',
        timeout: 30_000,
        intervals: [500],
      })
      .toBe(true);

    expect(readFileSync(existing, 'utf8'), 'the existing orphaned file was overwritten').toBe('existing');
    expect(existsSync(incoming), 'the orphan stayed in the scan directory').toBe(false);
    const moved = readdirSync(HOST_ORPHANED_DIR).filter((name) => name.startsWith('collision.bin_'));
    expect(moved).toHaveLength(1);
    expect(readFileSync(join(HOST_ORPHANED_DIR, moved[0]), 'utf8'), 'the moved orphan content changed').toBe(
      'incoming',
    );
  });

  test('a symlink in the scan directory is left alone together with its target', async () => {
    test.setTimeout(90_000);

    const keep = buildFolderTorrent(HOST_SLUG, 'keep', 32_768);
    await qbit.addTorrent({
      metainfo: keep.metainfo,
      savePath: CLIENT_SAVE_PATH,
      name: keep.name,
      infoHash: keep.infoHash,
    });
    await expect
      .poll(async () => {
        const want = keep.infoHash.toLowerCase();
        return (await qbit.listTorrents()).some((t) => t.hash.toLowerCase() === want);
      }, {
        message: 'the active torrent never registered',
        timeout: 20_000,
        intervals: [500],
      })
      .toBe(true);

    const symlinkPath = join(HOST_SLUG, 'keep-link');
    symlinkSync('keep', symlinkPath, 'dir');
    writeFileShared(join(HOST_SLUG, 'orphan.bin'), 'orphan');

    const trig = await triggerJob(token, 'DownloadCleaner');
    expect(trig.ok, `triggerJob: ${trig.status}`).toBe(true);

    await expect
      .poll(() => existsSync(join(HOST_ORPHANED_DIR, 'orphan.bin')), {
        message: 'the control orphan was never moved',
        timeout: 30_000,
        intervals: [500],
      })
      .toBe(true);

    expect(lstatSync(symlinkPath).isSymbolicLink(), 'the symlink was removed from the scan directory').toBe(true);
    expect(existsSync(join(HOST_SLUG, 'keep', 'data.bin')), 'the symlink target was moved').toBe(true);
    expect(existsSync(join(HOST_ORPHANED_DIR, 'keep-link')), 'the symlink was moved').toBe(false);
    expect(existsSync(join(HOST_ORPHANED_DIR, 'keep')), 'the symlink target was moved').toBe(false);
  });
});
