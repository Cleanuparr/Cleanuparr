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

const SLUG = 'qbittorrent-category-event';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const SOURCE_CATEGORY = 'event-unlinked-source';
const TARGET_CATEGORY = 'cleanuparr-event-target';

const qbit = new QBittorrentDriver();

test.describe.serial('Download Cleaner live CategoryChanged event', () => {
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
    clientId = await createCleanerQBitClient(token, qbit, 'qBittorrent category event e2e', {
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

  test('records the source and target categories for a live unlinked category change', async () => {
    test.setTimeout(120_000);
    const res = await updateUnlinkedConfig(token, clientId, {
      enabled: true,
      targetCategory: TARGET_CATEGORY,
      useTag: false,
      recheckHardLinksBeforeCleanup: false,
      ignoredRootDirs: [],
      categories: [SOURCE_CATEGORY],
    });
    expect(res.ok, `updateUnlinkedConfig: ${res.status} ${await res.text()}`).toBe(true);

    const torrent = await addSeedingTorrent(qbit, {
      hostSavePath: HOST_SLUG,
      clientSavePath: CLIENT_SAVE_PATH,
      name: 'category-event-torrent',
      category: SOURCE_CATEGORY,
      announce: DEAD_ANNOUNCE,
    });

    await runJob(token, 'DownloadCleaner');

    await expect
      .poll(() => qbit.getTorrentCategory(torrent.infoHash), {
        message: 'the unlinked category change did not happen in the client',
        timeout: 30_000,
      })
      .toBe(TARGET_CATEGORY);
    await expect
      .poll(async () => (await eventsFor(api, 'CategoryChanged', torrent.infoHash)).length, {
        message: 'the CategoryChanged event was not recorded',
        timeout: 30_000,
      })
      .toBeGreaterThanOrEqual(1);
    const events = await eventsFor(api, 'CategoryChanged', torrent.infoHash);
    expect(events[0].oldCategory, 'the event lost the old category').toBe(SOURCE_CATEGORY);
    expect(events[0].newCategory, 'the event lost the new category').toBe(TARGET_CATEGORY);
  });
});
