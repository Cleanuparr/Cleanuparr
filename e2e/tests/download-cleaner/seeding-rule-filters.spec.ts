import { test, expect } from '@playwright/test';
import { join } from 'node:path';
import { loginAndGetToken, runJob } from '../helpers/app-api';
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
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';

const SLUG = 'qbittorrent-seeding-filters';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const ALIVE_ANNOUNCE = 'http://127.0.0.1:6969/announce';

const qbit = new QBittorrentDriver();

test.describe.serial('Seeding rule filters', () => {
  let token: string;
  let clientId: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  const ruleIds: string[] = [];

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await prepareQBit(qbit, HOST_SLUG);
    clientId = await createCleanerQBitClient(token, qbit, 'qBittorrent seeding filters e2e');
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
      ...ruleIds.map((id) => () => deleteRule(token, id)),
      () => deleteClient(token, clientId),
      () => restoreDownloadCleaner(token, previousCleaner),
    ]);
  });

  async function addTorrent(
    name: string,
    category: string,
    options: { announce?: string; tags?: string[]; isPrivate?: boolean } = {},
  ) {
    return addSeedingTorrent(qbit, {
      hostSavePath: HOST_SLUG,
      clientSavePath: CLIENT_SAVE_PATH,
      name,
      category,
      announce: options.announce ?? DEAD_ANNOUNCE,
      tags: options.tags,
      isPrivate: options.isPrivate,
    });
  }

  test('tagsAny removes only torrents with one of the tags', async () => {
    ruleIds.push(
      await addSeedingRule(token, clientId, {
        name: 'tags any filter',
        categories: ['filter-tags'],
        tagsAny: ['alpha', 'beta'],
        maxSeedTime: 0,
      }),
    );
    const match = await addTorrent('filters-tags-match', 'filter-tags', { tags: ['beta'] });
    const miss = await addTorrent('filters-tags-miss', 'filter-tags', { tags: ['gamma'] });

    await runJob(token, 'DownloadCleaner');

    expect(await isTorrentPresent(qbit, match.infoHash), 'the tagsAny torrent was kept').toBe(false);
    expect(await isTorrentPresent(qbit, miss.infoHash), 'the torrent with none of the tagsAny tags was removed').toBe(true);
  });

  test('trackerPatterns removes only torrents on a matching tracker', async () => {
    ruleIds.push(
      await addSeedingRule(token, clientId, {
        name: 'tracker filter',
        categories: ['filter-tracker'],
        trackerPatterns: ['tracker.invalid'],
        maxSeedTime: 0,
      }),
    );
    const match = await addTorrent('filters-tracker-match', 'filter-tracker', { announce: DEAD_ANNOUNCE });
    const miss = await addTorrent('filters-tracker-miss', 'filter-tracker', { announce: ALIVE_ANNOUNCE });

    await runJob(token, 'DownloadCleaner');

    expect(await isTorrentPresent(qbit, match.infoHash), 'the tracker-matching torrent was kept').toBe(false);
    expect(await isTorrentPresent(qbit, miss.infoHash), 'the torrent on another tracker was removed').toBe(true);
  });

  test('a private rule removes only private torrents', async () => {
    ruleIds.push(
      await addSeedingRule(token, clientId, {
        name: 'private filter',
        categories: ['filter-privacy'],
        privacyType: 'Private',
        maxSeedTime: 0,
      }),
    );
    const match = await addTorrent('filters-private-match', 'filter-privacy', { isPrivate: true });
    const miss = await addTorrent('filters-public-miss', 'filter-privacy', { isPrivate: false });

    await runJob(token, 'DownloadCleaner');

    expect(await isTorrentPresent(qbit, match.infoHash), 'the private torrent was kept').toBe(false);
    expect(await isTorrentPresent(qbit, miss.infoHash), 'the public torrent was removed by a private rule').toBe(true);
  });
});
