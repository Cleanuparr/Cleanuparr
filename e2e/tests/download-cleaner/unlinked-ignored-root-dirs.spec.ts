import { test, expect } from '@playwright/test';
import { linkSync } from 'node:fs';
import { join } from 'node:path';
import { loginAndGetToken, runJob, updateUnlinkedConfig } from '../helpers/app-api';
import {
  CleanerConfigSnapshot,
  DEAD_ANNOUNCE,
  HOST_DOWNLOADS,
  addSeedingTorrent,
  clearDownloadClients,
  createCleanerQBitClient,
  deleteClient,
  enableDownloadCleaner,
  prepareQBit,
  resetQBitWorkspace,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { mkdirShared } from '../helpers/shared-volume';
import { chmodIgnoringEPERM } from '../helpers/torrent-fixtures';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';

const SLUG = 'qbittorrent-unlinked-ignored';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const HOST_IGNORED_ROOT = join(HOST_SLUG, 'ignored-root');
const APP_SLUG = `/e2e-downloads/qbittorrent/${SLUG}`;
const APP_IGNORED_ROOT = `${APP_SLUG}/ignored-root`;
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const CATEGORY = 'unlinked-ignored';
const TARGET_CATEGORY = 'cleanuparr-unlinked';

const qbit = new QBittorrentDriver();

test.describe.serial('Unlinked downloads ignored root dirs', () => {
  let token: string;
  let clientId: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    mkdirShared(HOST_IGNORED_ROOT);
    await prepareQBit(qbit, HOST_SLUG);
    clientId = await createCleanerQBitClient(token, qbit, 'qBittorrent unlinked ignored root e2e', {
      remapTarget: '/e2e-downloads/qbittorrent',
    });
  });

  test.beforeEach(async () => {
    await resetQBitWorkspace(qbit, HOST_SLUG);
    mkdirShared(HOST_IGNORED_ROOT);
    chmodIgnoringEPERM(HOST_SLUG, 0o777);
    chmodIgnoringEPERM(HOST_IGNORED_ROOT, 0o777);
  });

  test.afterEach(async (_args, testInfo) => {
    await runCleanup(testInfo, [() => qbit.clearAllTorrents()]);
  });

  test.afterAll(async (_args, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => deleteClient(token, clientId),
      () => restoreDownloadCleaner(token, previousCleaner),
    ]);
  });

  async function addSeeding(hostSavePath: string, clientSavePath: string, name: string) {
    return addSeedingTorrent(qbit, {
      hostSavePath,
      clientSavePath,
      name,
      category: CATEGORY,
      announce: DEAD_ANNOUNCE,
    });
  }

  test('ignoredRootDirs moves a hardlinked torrent whose links sit inside the ignored root', async () => {
    test.setTimeout(120_000);

    const insideRoot = join(HOST_IGNORED_ROOT, 'inside');
    mkdirShared(insideRoot);
    const inside = await addSeeding(insideRoot, `${CLIENT_SAVE_PATH}/ignored-root/inside`, 'inside-torrent');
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

    await runJob(token, 'DownloadCleaner');

    expect(
      await qbit.getTorrentCategory(inside.infoHash),
      'the torrent hardlinked inside the ignored root was not moved',
    ).toBe(TARGET_CATEGORY);
    expect(await qbit.getTorrentCategory(outside.infoHash), 'the hardlinked torrent outside the ignored root moved').toBe(
      CATEGORY,
    );
  });
});
