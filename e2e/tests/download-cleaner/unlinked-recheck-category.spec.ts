import { test, expect } from '@playwright/test';
import { linkSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { loginAndGetToken, runJob, updateUnlinkedConfig } from '../helpers/app-api';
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
  resetQBitWorkspace,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { mkdirShared } from '../helpers/shared-volume';
import { chmodIgnoringEPERM } from '../helpers/torrent-fixtures';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';

const SLUG = 'qbittorrent-recheck-category';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const HARDLINK_DIR = join(HOST_SLUG, 'hardlinks');
const TARGET_CATEGORY = 'cleanuparr-unlinked-category';
const SOURCE_CATEGORY = 'unlinked-source-category';

const qbit = new QBittorrentDriver();

test.describe.serial('Unlinked hardlink recheck on a category-marked torrent', () => {
  let token: string;
  let clientId: string;
  let ruleId: string | undefined;
  let previousCleaner: CleanerConfigSnapshot | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await prepareQBit(qbit, HOST_SLUG);
    clientId = await createCleanerQBitClient(token, qbit, 'qBittorrent recheck category e2e', {
      remapTarget: '/e2e-downloads/qbittorrent',
    });
  });

  test.beforeEach(async () => {
    await resetQBitWorkspace(qbit, HOST_SLUG);
  });

  test.afterEach(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => deleteRule(token, ruleId),
      async () => rmSync(HARDLINK_DIR, { recursive: true, force: true }),
    ]);
    ruleId = undefined;
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => deleteRule(token, ruleId),
      () => deleteClient(token, clientId),
      () => restoreDownloadCleaner(token, previousCleaner),
    ]);
  });

  async function addTorrent(name: string) {
    return addSeedingTorrent(qbit, {
      hostSavePath: HOST_SLUG,
      clientSavePath: CLIENT_SAVE_PATH,
      name,
      category: TARGET_CATEGORY,
      announce: DEAD_ANNOUNCE,
    });
  }

  test('keeps a category-marked torrent with hardlinks and stops the control', async () => {
    test.setTimeout(120_000);

    const unlinkedRes = await updateUnlinkedConfig(token, clientId, {
      enabled: true,
      targetCategory: TARGET_CATEGORY,
      useTag: false,
      recheckHardLinksBeforeCleanup: true,
      ignoredRootDirs: [],
      categories: [SOURCE_CATEGORY],
    });
    expect(unlinkedRes.ok, `updateUnlinkedConfig: ${unlinkedRes.status}`).toBe(true);

    ruleId = await addSeedingRule(token, clientId, {
      name: 'category recheck stop',
      categories: [TARGET_CATEGORY],
      maxSeedTime: 0,
      action: 'Stop',
      deleteSourceFiles: false,
    });

    const control = await addTorrent('recheck-category-control');
    const relinked = await addTorrent('recheck-category-relinked');

    mkdirShared(HARDLINK_DIR);
    chmodIgnoringEPERM(HOST_SLUG, 0o777);
    linkSync(join(relinked.contentPath, 'data.bin'), join(HARDLINK_DIR, 'data.bin'));

    await runJob(token, 'DownloadCleaner');

    await expect
      .poll(() => qbit.isStopped(control.infoHash), {
        message: 'the unlinked control torrent was not stopped',
        timeout: 30_000,
        intervals: [500],
      })
      .toBe(true);
    expect(await isTorrentPresent(qbit, relinked.infoHash), 'the hardlinked torrent is gone').toBe(true);
    expect(await qbit.isStopped(relinked.infoHash), 'the hardlinked category-marked torrent was stopped').toBe(false);
  });
});
