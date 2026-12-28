import { test, expect } from '@playwright/test';
import { existsSync, lstatSync, readFileSync, readdirSync, symlinkSync } from 'node:fs';
import { join } from 'node:path';
import { loginAndGetToken, runJob, updateOrphanedFilesConfig } from '../helpers/app-api';
import {
  CleanerConfigSnapshot,
  HOST_DOWNLOADS,
  applyGeneralConfig,
  clearDownloadClients,
  createCleanerQBitClient,
  deleteClient,
  enableDownloadCleaner,
  isTorrentPresent,
  prepareQBit,
  resetQBitWorkspace,
  restoreDownloadCleaner,
  restoreGeneralConfig,
  runCleanup,
  snapshotGeneralConfig,
} from '../helpers/download-cleaner';
import { mkdirShared, writeFileShared } from '../helpers/shared-volume';
import { agePoolEntry, ORPHAN_FILES_VOLUME, takeAgedDirectory, takeAgedFile } from '../helpers/orphan-pool';
import { buildFolderTorrent } from '../helpers/torrent-fixtures';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';

const SLUG = 'qbittorrent-orphan-safety';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const HOST_ORPHANED_DIR = join(HOST_SLUG, 'orphaned');
const APP_SCAN_DIR = `/e2e-downloads/qbittorrent/${SLUG}`;
const APP_ORPHANED_DIR = `${APP_SCAN_DIR}/orphaned`;
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;

const qbit = new QBittorrentDriver();

test.describe.serial('Orphaned files collision and symlink safety', () => {
  let token: string;
  let clientId: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  let previousGeneral: Record<string, unknown> | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    previousGeneral = await snapshotGeneralConfig(token);
    await applyGeneralConfig(token, previousGeneral, { dryRun: false });

    await prepareQBit(qbit, HOST_SLUG);
    clientId = await createCleanerQBitClient(token, qbit, 'qBittorrent orphan safety e2e', {
      remapTarget: '/e2e-downloads/qbittorrent',
    });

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
    await resetQBitWorkspace(qbit, HOST_SLUG);
    mkdirShared(HOST_ORPHANED_DIR);
  });

  test.afterEach(async ({}, testInfo) => {
    await runCleanup(testInfo, [() => qbit.clearAllTorrents()]);
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => deleteClient(token, clientId),
      () => restoreDownloadCleaner(token, previousCleaner),
      () => restoreGeneralConfig(token, previousGeneral),
    ]);
  });

  test('a name collision in the orphaned directory overwrites nothing', async () => {
    test.setTimeout(90_000);

    const existing = join(HOST_ORPHANED_DIR, 'collision.bin');
    const incoming = takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_SLUG, 'collision.bin'), 'incoming');
    writeFileShared(existing, 'existing');

    await runJob(token, 'DownloadCleaner');

    expect(
      readdirSync(HOST_ORPHANED_DIR).some((name) => name.startsWith('collision.bin_')),
      'the colliding orphan was never moved under a unique name',
    ).toBe(true);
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

    const keepDir = takeAgedDirectory(ORPHAN_FILES_VOLUME, join(HOST_SLUG, 'keep'));
    const keep = buildFolderTorrent(HOST_SLUG, 'keep', 32_768);
    agePoolEntry(ORPHAN_FILES_VOLUME, keepDir);
    await qbit.addTorrent({
      metainfo: keep.metainfo,
      savePath: CLIENT_SAVE_PATH,
      name: keep.name,
      infoHash: keep.infoHash,
    });
    await expect
      .poll(() => isTorrentPresent(qbit, keep.infoHash), {
        message: 'the active torrent never registered',
        timeout: 20_000,
        intervals: [500],
      })
      .toBe(true);

    const symlinkPath = join(HOST_SLUG, 'keep-link');
    symlinkSync('keep', symlinkPath, 'dir');
    takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_SLUG, 'orphan.bin'), 'orphan');

    await runJob(token, 'DownloadCleaner');

    expect(existsSync(join(HOST_ORPHANED_DIR, 'orphan.bin')), 'the control orphan was never moved').toBe(true);
    expect(lstatSync(symlinkPath).isSymbolicLink(), 'the symlink was removed from the scan directory').toBe(true);
    expect(existsSync(join(HOST_SLUG, 'keep', 'data.bin')), 'the symlink target was moved').toBe(true);
    expect(existsSync(join(HOST_ORPHANED_DIR, 'keep-link')), 'the symlink was moved').toBe(false);
    expect(existsSync(join(HOST_ORPHANED_DIR, 'keep')), 'the symlink target was moved').toBe(false);
  });
});
