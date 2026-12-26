import { test, expect } from '@playwright/test';
import { join } from 'node:path';
import { loginAndGetToken, runJob } from '../helpers/app-api';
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
  isTorrentPresent,
  prepareQBit,
  resetQBitWorkspace,
  restoreDownloadCleaner,
  restoreGeneralConfig,
  runCleanup,
  snapshotGeneralConfig,
  updateCleanerIgnoredDownloads,
} from '../helpers/download-cleaner';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';

const SLUG = 'qbittorrent-ignored-downloads';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const CATEGORY = 'ignore-guard';

const qbit = new QBittorrentDriver();

test.describe.serial('Download Cleaner ignored downloads', () => {
  let token: string;
  let clientId: string;
  let ruleId: string | undefined;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  let previousGeneral: Record<string, unknown> | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    previousGeneral = await snapshotGeneralConfig(token);
    await applyGeneralConfig(token, previousGeneral, { ignoredDownloads: [] });
    await prepareQBit(qbit, HOST_SLUG);
    clientId = await createCleanerQBitClient(token, qbit, 'qBittorrent ignored downloads e2e');
    ruleId = await addSeedingRule(token, clientId, {
      name: 'ignored downloads control rule',
      categories: [CATEGORY],
      maxSeedTime: 0,
    });
  });

  test.beforeEach(async () => {
    await resetQBitWorkspace(qbit, HOST_SLUG);
  });

  test.afterEach(async (_args, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => updateCleanerIgnoredDownloads(token, []),
      () =>
        previousGeneral
          ? applyGeneralConfig(token, previousGeneral, { ignoredDownloads: [] })
          : Promise.resolve(),
    ]);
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

  async function addTorrent(name: string) {
    return addSeedingTorrent(qbit, {
      hostSavePath: HOST_SLUG,
      clientSavePath: CLIENT_SAVE_PATH,
      name,
      category: CATEGORY,
      announce: DEAD_ANNOUNCE,
    });
  }

  test('keeps a torrent matched by the Download Cleaner ignored list', async () => {
    test.setTimeout(120_000);

    const keep = await addTorrent('ignored-cleaner');
    const control = await addTorrent('ignored-cleaner-control');
    await updateCleanerIgnoredDownloads(token, [keep.infoHash]);
    await applyGeneralConfig(token, previousGeneral as Record<string, unknown>, { ignoredDownloads: [] });

    await runJob(token, 'DownloadCleaner');

    expect(await isTorrentPresent(qbit, control.infoHash), 'the non-ignored control torrent survived').toBe(false);
    expect(
      await isTorrentPresent(qbit, keep.infoHash),
      'the Download Cleaner ignored torrent was removed',
    ).toBe(true);
  });

  test('keeps a torrent matched by the General ignored list', async () => {
    test.setTimeout(120_000);

    const keep = await addTorrent('ignored-general');
    const control = await addTorrent('ignored-general-control');
    await updateCleanerIgnoredDownloads(token, []);
    await applyGeneralConfig(token, previousGeneral as Record<string, unknown>, {
      ignoredDownloads: [keep.infoHash],
    });

    await runJob(token, 'DownloadCleaner');

    expect(await isTorrentPresent(qbit, control.infoHash), 'the non-ignored control torrent survived').toBe(false);
    expect(await isTorrentPresent(qbit, keep.infoHash), 'the General ignored torrent was removed').toBe(true);
  });
});
