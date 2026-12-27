import { test, expect } from '@playwright/test';
import { existsSync } from 'node:fs';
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

const SLUG = 'qbittorrent-seeding-actions';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;

const qbit = new QBittorrentDriver();

test.describe.serial('Seeding rule actions', () => {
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
    clientId = await createCleanerQBitClient(token, qbit, 'qBittorrent seeding rule actions e2e');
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

  async function addRule(options: Parameters<typeof addSeedingRule>[2]): Promise<void> {
    ruleIds.push(await addSeedingRule(token, clientId, options));
  }

  async function addTorrent(name: string, category: string) {
    return addSeedingTorrent(qbit, {
      hostSavePath: HOST_SLUG,
      clientSavePath: CLIENT_SAVE_PATH,
      name,
      category,
      announce: DEAD_ANNOUNCE,
    });
  }

  test('deleteSourceFiles false removes the torrent and keeps its files', async () => {
    test.setTimeout(120_000);

    await addRule({
      name: 'keep source files',
      categories: ['keep-source'],
      maxSeedTime: 0,
      deleteSourceFiles: false,
    });
    const torrent = await addTorrent('keep-source-files', 'keep-source');

    await runJob(token, 'DownloadCleaner');

    expect(await isTorrentPresent(qbit, torrent.infoHash), 'the torrent with deleteSourceFiles false survived').toBe(
      false,
    );
    expect(existsSync(torrent.contentPath), 'the torrent data was removed').toBe(true);
    expect(existsSync(join(torrent.contentPath, 'data.bin')), 'the torrent file was removed').toBe(true);
  });

  test('the lower-priority rule wins when two rules match a torrent', async () => {
    test.setTimeout(120_000);

    await addRule({
      name: 'delete first',
      categories: ['prio-delete'],
      priority: 1,
      action: 'Delete',
      deleteSourceFiles: true,
    });
    await addRule({
      name: 'stop second',
      categories: ['prio-delete'],
      priority: 2,
      action: 'Stop',
      deleteSourceFiles: false,
    });
    await addRule({
      name: 'stop first',
      categories: ['prio-stop'],
      priority: 3,
      action: 'Stop',
      deleteSourceFiles: false,
    });
    await addRule({
      name: 'delete second',
      categories: ['prio-stop'],
      priority: 4,
      action: 'Delete',
      deleteSourceFiles: true,
    });

    const deleteFirst = await addTorrent('priority-delete', 'prio-delete');
    const stopFirst = await addTorrent('priority-stop', 'prio-stop');

    await runJob(token, 'DownloadCleaner');

    await expect
      .poll(() => qbit.isStopped(stopFirst.infoHash), {
        message: 'the stop-first torrent was not stopped',
        timeout: 30_000,
        intervals: [500],
      })
      .toBe(true);
    expect(await isTorrentPresent(qbit, deleteFirst.infoHash), 'the delete-first torrent was not removed').toBe(false);
    expect(await isTorrentPresent(qbit, stopFirst.infoHash), 'the stop-first torrent was removed').toBe(true);
    expect(existsSync(stopFirst.contentPath), 'the stop-first torrent data was removed').toBe(true);
    expect(existsSync(deleteFirst.contentPath), 'the delete-first torrent data was kept').toBe(false);
  });
});
