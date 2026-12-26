import { test, expect } from '@playwright/test';
import { existsSync } from 'node:fs';
import { join } from 'node:path';
import { loginAndGetToken, runJob, updateUnlinkedConfig } from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';
import {
  CleanerConfigSnapshot,
  DEAD_ANNOUNCE,
  HOST_DOWNLOADS,
  addSeedingRule,
  addSeedingTorrent,
  applyGeneralConfig,
  clearDownloadClients,
  createCleanerQBitClient,
  deleteClient,
  deleteRule,
  enableDownloadCleaner,
  eventsFor,
  prepareQBit,
  resetQBitWorkspace,
  restoreDownloadCleaner,
  restoreGeneralConfig,
  runCleanup,
  snapshotGeneralConfig,
} from '../helpers/download-cleaner';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';

const SLUG = 'qbittorrent-dry-run';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const SEED_CATEGORY = 'dry-seed';
const UNLINKED_CATEGORY = 'dry-unlinked';
const TARGET_CATEGORY = 'cleanuparr-dry-target';

const qbit = new QBittorrentDriver();

test.describe.serial('Download Cleaner dry run', () => {
  let token: string;
  let api: CleanuparrApi;
  let clientId: string;
  let ruleId: string | undefined;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  let previousGeneral: Record<string, unknown> | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();
    api = new CleanuparrApi({ token });

    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    previousGeneral = await snapshotGeneralConfig(token);
    await applyGeneralConfig(token, previousGeneral, { dryRun: false });
    await prepareQBit(qbit, HOST_SLUG);
    clientId = await createCleanerQBitClient(token, qbit, 'qBittorrent dry run e2e', {
      remapTarget: '/e2e-downloads/qbittorrent',
    });
  });

  test.beforeEach(async () => {
    await resetQBitWorkspace(qbit, HOST_SLUG);
  });

  test.afterEach(async (_args, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => deleteRule(token, ruleId),
      () => restoreGeneralConfig(token, previousGeneral),
    ]);
    ruleId = undefined;
  });

  test.afterAll(async (_args, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => deleteRule(token, ruleId),
      () => deleteClient(token, clientId),
      () => restoreDownloadCleaner(token, previousCleaner),
      () => restoreGeneralConfig(token, previousGeneral),
    ]);
  });

  async function addTorrent(name: string, category: string) {
    return addSeedingTorrent(qbit, {
      hostSavePath: HOST_SLUG,
      clientSavePath: CLIENT_SAVE_PATH,
      name,
      category,
      announce: DEAD_ANNOUNCE,
    });
  }

  test('records dry run events without deleting a torrent or changing a category', async () => {
    test.setTimeout(120_000);

    ruleId = await addSeedingRule(token, clientId, {
      name: 'dry run delete rule',
      categories: [SEED_CATEGORY],
      maxSeedTime: 0,
    });

    const unlinkedRes = await updateUnlinkedConfig(token, clientId, {
      enabled: true,
      targetCategory: TARGET_CATEGORY,
      useTag: false,
      recheckHardLinksBeforeCleanup: false,
      ignoredRootDirs: [],
      categories: [UNLINKED_CATEGORY],
    });
    expect(unlinkedRes.ok, `updateUnlinkedConfig: ${unlinkedRes.status}`).toBe(true);

    const seed = await addTorrent('dry-seed-torrent', SEED_CATEGORY);
    const unlinked = await addTorrent('dry-unlinked-torrent', UNLINKED_CATEGORY);

    await applyGeneralConfig(token, previousGeneral as Record<string, unknown>, { dryRun: true });

    await runJob(token, 'DownloadCleaner');

    const cleaned = await eventsFor(api, 'DownloadCleaned', seed.infoHash);
    const changed = await eventsFor(api, 'CategoryChanged', unlinked.infoHash);
    expect(cleaned.length, 'the DownloadCleaned dry run event was not recorded').toBeGreaterThan(0);
    expect(changed.length, 'the CategoryChanged dry run event was not recorded').toBeGreaterThan(0);
    expect(cleaned.every((e) => e.isDryRun === true), 'DownloadCleaned was not marked dry run').toBe(true);
    expect(changed.every((e) => e.isDryRun === true), 'CategoryChanged was not marked dry run').toBe(true);
    expect(changed[0].oldCategory).toBe(UNLINKED_CATEGORY);
    expect(changed[0].newCategory).toBe(TARGET_CATEGORY);

    const present = (await qbit.listTorrents()).map((t) => t.hash.toLowerCase());
    expect(present).toContain(seed.infoHash.toLowerCase());
    expect(present).toContain(unlinked.infoHash.toLowerCase());
    expect(existsSync(seed.contentPath), 'the dry run removed the torrent data').toBe(true);
    expect(await qbit.getTorrentCategory(unlinked.infoHash), 'the dry run changed the category').toBe(UNLINKED_CATEGORY);
  });
});
