import { join } from 'node:path';
import { test, expect } from '@playwright/test';
import { loginAndGetToken, runJob, updateUnlinkedConfig } from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';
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
  eventsFor,
  prepareQBit,
  resetQBitWorkspace,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';

const SLUG = 'qbittorrent-unlinked-disabled';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const SOURCE_CATEGORY = 'unlinked-disabled-source';
const CONTROL_CATEGORY = 'unlinked-disabled-control';
const TARGET_CATEGORY = 'cleanuparr-unlinked-disabled';

const qbit = new QBittorrentDriver();

test.describe.serial('Disabled unlinked config is a no-op', () => {
  let token: string;
  let api: CleanuparrApi;
  let clientId: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  const ruleIds: string[] = [];

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();
    api = new CleanuparrApi({ token });
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await prepareQBit(qbit, HOST_SLUG);
    clientId = await createCleanerQBitClient(token, qbit, 'qBittorrent unlinked disabled e2e', {
      remapTarget: '/e2e-downloads/qbittorrent',
    });
  });

  test.beforeEach(async () => {
    await resetQBitWorkspace(qbit, HOST_SLUG);
  });

  test.afterEach(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      ...ruleIds.splice(0).map((id) => () => deleteRule(token, id)),
    ]);
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => deleteClient(token, clientId),
      () => restoreDownloadCleaner(token, previousCleaner),
    ]);
  });

  test('leaves a source torrent alone while a seeding rule still removes the control', async () => {
    test.setTimeout(120_000);

    const unlinkedRes = await updateUnlinkedConfig(token, clientId, {
      enabled: false,
      targetCategory: TARGET_CATEGORY,
      useTag: false,
      recheckHardLinksBeforeCleanup: false,
      ignoredRootDirs: [],
      categories: [SOURCE_CATEGORY],
    });
    expect(unlinkedRes.ok, `updateUnlinkedConfig: ${unlinkedRes.status}`).toBe(true);

    ruleIds.push(
      await addSeedingRule(token, clientId, {
        name: 'unlinked disabled control',
        categories: [CONTROL_CATEGORY],
        maxSeedTime: 0,
        action: 'Delete',
        deleteSourceFiles: false,
      }),
    );

    const source = await addSeedingTorrent(qbit, {
      hostSavePath: HOST_SLUG,
      clientSavePath: CLIENT_SAVE_PATH,
      name: 'unlinked-disabled-source',
      category: SOURCE_CATEGORY,
      announce: DEAD_ANNOUNCE,
    });
    const control = await addSeedingTorrent(qbit, {
      hostSavePath: HOST_SLUG,
      clientSavePath: CLIENT_SAVE_PATH,
      name: 'unlinked-disabled-control',
      category: CONTROL_CATEGORY,
      announce: DEAD_ANNOUNCE,
    });

    await runJob(token, 'DownloadCleaner');

    expect((await qbit.listTorrents()).some((t) => t.hash.toLowerCase() === control.infoHash.toLowerCase()), 'the control torrent was not removed').toBe(false);
    expect((await qbit.listTorrents()).some((t) => t.hash.toLowerCase() === source.infoHash.toLowerCase()), 'the disabled source torrent was removed').toBe(true);
    expect(await qbit.getTorrentCategory(source.infoHash), 'the disabled unlinked config changed the category').toBe(SOURCE_CATEGORY);
    expect(await eventsFor(api, 'CategoryChanged', source.infoHash), 'the disabled unlinked config emitted a category change').toEqual([]);
  });
});
