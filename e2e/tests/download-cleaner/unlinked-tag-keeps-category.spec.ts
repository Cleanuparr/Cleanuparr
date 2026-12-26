import { join } from 'node:path';
import { loginAndGetToken, runJob, updateUnlinkedConfig } from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';
import {
  CleanerConfigSnapshot,
  DEAD_ANNOUNCE,
  HOST_DOWNLOADS,
  addSeedingTorrent,
  clearDownloadClients,
  createCleanerQBitClient,
  deleteClient,
  enableDownloadCleaner,
  eventsFor,
  prepareQBit,
  resetQBitWorkspace,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { test, expect } from '@playwright/test';

const SLUG = 'qbittorrent-unlinked-tag';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const CATEGORY = 'unlinked-tag-src';
const TARGET_CATEGORY = 'cleanuparr-unlinked-tag';

const qbit = new QBittorrentDriver();

test.describe.serial('qBittorrent unlinked tag mode keeps the category', () => {
  let token: string;
  let api: CleanuparrApi;
  let clientId: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    api = new CleanuparrApi({ token });
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await prepareQBit(qbit, HOST_SLUG);
    clientId = await createCleanerQBitClient(token, qbit, 'qBittorrent unlinked tag e2e', {
      remapTarget: '/e2e-downloads/qbittorrent',
    });
  });

  test.beforeEach(async () => {
    await resetQBitWorkspace(qbit, HOST_SLUG);
  });

  test.afterEach(async ({}, testInfo) => {
    await runCleanup(testInfo, [() => qbit.clearAllTorrents()]);
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => deleteClient(token, clientId),
      () => restoreDownloadCleaner(token, previousCleaner),
    ]);
  });

  test('adds the target tag and leaves the source category unchanged', async () => {
    test.setTimeout(120_000);

    const unlinkedRes = await updateUnlinkedConfig(token, clientId, {
      enabled: true,
      targetCategory: TARGET_CATEGORY,
      useTag: true,
      recheckHardLinksBeforeCleanup: false,
      ignoredRootDirs: [],
      categories: [CATEGORY],
    });
    expect(unlinkedRes.ok, `updateUnlinkedConfig: ${unlinkedRes.status}`).toBe(true);

    const torrent = await addSeedingTorrent(qbit, {
      hostSavePath: HOST_SLUG,
      clientSavePath: CLIENT_SAVE_PATH,
      name: 'unlinked-tag',
      category: CATEGORY,
      announce: DEAD_ANNOUNCE,
    });

    await runJob(token, 'DownloadCleaner');

    await expect
      .poll(async () => (await qbit.getTorrentTags(torrent.infoHash)).map((tag) => tag.toLowerCase()), {
        message: 'the unlinked target tag was not added',
        timeout: 30_000,
      })
      .toContain(TARGET_CATEGORY.toLowerCase());
    expect(await qbit.getTorrentCategory(torrent.infoHash), 'the category was changed in tag mode').toBe(CATEGORY);
    await expect
      .poll(async () => (await eventsFor(api, 'CategoryChanged', torrent.infoHash)).length, {
        message: 'the CategoryChanged event was not recorded',
        timeout: 30_000,
      })
      .toBeGreaterThanOrEqual(1);
    const events = await eventsFor(api, 'CategoryChanged', torrent.infoHash);
    expect(events[0].oldCategory, 'tag mode reported the target category as the old category').toBe(CATEGORY);
    expect(events[0].newCategory).toBe(TARGET_CATEGORY);
  });
});
