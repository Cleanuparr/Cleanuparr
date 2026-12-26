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

const SLUG = 'qbittorrent-seeding-guards';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const CONTROL_CATEGORY = 'guard-control';
const ALIVE_ANNOUNCE = 'http://127.0.0.1:6969/announce';

const qbit = new QBittorrentDriver();

test.describe.serial('Seeding rule guards', () => {
  let token: string;
  let clientId: string;
  let controlRuleId: string | undefined;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  const testRuleIds: string[] = [];

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await prepareQBit(qbit, HOST_SLUG);
    clientId = await createCleanerQBitClient(token, qbit, 'qBittorrent seeding rule guards e2e');
    controlRuleId = await addSeedingRule(token, clientId, {
      name: 'guard control',
      categories: [CONTROL_CATEGORY],
      maxSeedTime: 0,
    });
  });

  test.beforeEach(async () => {
    await resetQBitWorkspace(qbit, HOST_SLUG);
  });

  test.afterEach(async (_args, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      ...testRuleIds.splice(0).map((id) => () => deleteRule(token, id)),
    ]);
  });

  test.afterAll(async (_args, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => deleteRule(token, controlRuleId),
      () => deleteClient(token, clientId),
      () => restoreDownloadCleaner(token, previousCleaner),
    ]);
  });

  async function addTorrent(
    name: string,
    category: string,
    announce = DEAD_ANNOUNCE,
    options: { tags?: string[]; isPrivate?: boolean } = {},
  ) {
    return addSeedingTorrent(qbit, {
      hostSavePath: HOST_SLUG,
      clientSavePath: CLIENT_SAVE_PATH,
      name,
      category,
      announce,
      ...options,
    });
  }

  test('keeps a torrent below minSeeders while removing a control above it', async () => {
    test.setTimeout(90_000);

    testRuleIds.push(
      await addSeedingRule(token, clientId, {
        name: 'min seeders guard',
        categories: ['guard-min-seeders'],
        minSeeders: 1,
        maxSeedTime: 0,
      }),
    );
    const keep = await addTorrent('min-seeders-keep', 'guard-min-seeders');
    const control = await addTorrent('min-seeders-control', 'guard-min-seeders', ALIVE_ANNOUNCE);

    await qbit.forceStart(control.infoHash);
    await expect
      .poll(async () => (await qbit.getSwarmSeeds(control.infoHash)) ?? 0, {
        message: 'the live control torrent never reported a seeder',
        timeout: 30_000,
        intervals: [500],
      })
      .toBeGreaterThanOrEqual(1);

    await runJob(token, 'DownloadCleaner');
    expect(await isTorrentPresent(qbit, control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isTorrentPresent(qbit, keep.infoHash), 'the torrent below minSeeders was removed').toBe(true);
  });

  test('keeps a torrent whose ratio is not reached while removing a control', async () => {
    test.setTimeout(90_000);

    testRuleIds.push(
      await addSeedingRule(token, clientId, {
        name: 'ratio guard',
        categories: ['guard-ratio'],
        maxRatio: 5,
        maxSeedTime: -1,
      }),
    );
    const keep = await addTorrent('ratio-keep', 'guard-ratio');
    const control = await addTorrent('ratio-control', CONTROL_CATEGORY);

    await runJob(token, 'DownloadCleaner');
    expect(await isTorrentPresent(qbit, control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isTorrentPresent(qbit, keep.infoHash), 'the torrent below maxRatio was removed').toBe(true);
  });

  test('keeps a torrent below minSeedTime even when the ratio is reached', async () => {
    test.setTimeout(90_000);

    testRuleIds.push(
      await addSeedingRule(token, clientId, {
        name: 'min seed time guard',
        categories: ['guard-min-time'],
        maxRatio: 0,
        minSeedTime: 1,
        maxSeedTime: -1,
      }),
    );
    const keep = await addTorrent('min-time-keep', 'guard-min-time');
    const control = await addTorrent('min-time-control', CONTROL_CATEGORY);

    await runJob(token, 'DownloadCleaner');
    expect(await isTorrentPresent(qbit, control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isTorrentPresent(qbit, keep.infoHash), 'the torrent below minSeedTime was removed').toBe(true);
  });

  test('keeps a torrent whose max seed time is not reached while removing a control', async () => {
    test.setTimeout(90_000);

    testRuleIds.push(
      await addSeedingRule(token, clientId, {
        name: 'max seed time guard',
        categories: ['guard-max-time'],
        maxRatio: -1,
        maxSeedTime: 24,
      }),
    );
    const keep = await addTorrent('max-time-keep', 'guard-max-time');
    const control = await addTorrent('max-time-control', CONTROL_CATEGORY);

    await runJob(token, 'DownloadCleaner');
    expect(await isTorrentPresent(qbit, control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isTorrentPresent(qbit, keep.infoHash), 'the torrent below maxSeedTime was removed').toBe(true);
  });

  test('keeps a private torrent under a public rule while removing a public control', async () => {
    test.setTimeout(90_000);

    testRuleIds.push(
      await addSeedingRule(token, clientId, {
        name: 'privacy guard',
        categories: ['guard-privacy'],
        privacyType: 'Public',
        maxSeedTime: 0,
      }),
    );
    const keep = await addTorrent('privacy-keep', 'guard-privacy', DEAD_ANNOUNCE, { isPrivate: true });
    const control = await addTorrent('privacy-control', 'guard-privacy', ALIVE_ANNOUNCE, { isPrivate: false });

    await runJob(token, 'DownloadCleaner');
    expect(await isTorrentPresent(qbit, control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isTorrentPresent(qbit, keep.infoHash), 'the private torrent matched a public-only rule').toBe(true);
  });

  test('keeps a torrent missing a required tag while removing a fully tagged control', async () => {
    test.setTimeout(90_000);

    testRuleIds.push(
      await addSeedingRule(token, clientId, {
        name: 'tags all guard',
        categories: ['guard-tags'],
        tagsAll: ['alpha', 'beta'],
        maxSeedTime: 0,
      }),
    );
    const keep = await addTorrent('tags-keep', 'guard-tags', DEAD_ANNOUNCE, { tags: ['alpha'] });
    const control = await addTorrent('tags-control', 'guard-tags', DEAD_ANNOUNCE, { tags: ['alpha', 'beta'] });

    await runJob(token, 'DownloadCleaner');
    expect(await isTorrentPresent(qbit, control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isTorrentPresent(qbit, keep.infoHash), 'the torrent missing a tagsAll entry was removed').toBe(true);
  });

  test('keeps a torrent whose category has no rule while removing a control', async () => {
    test.setTimeout(90_000);

    const keep = await addTorrent('unruled-keep', 'guard-unruled');
    const control = await addTorrent('unruled-control', CONTROL_CATEGORY);

    await runJob(token, 'DownloadCleaner');
    expect(await isTorrentPresent(qbit, control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isTorrentPresent(qbit, keep.infoHash), 'the torrent in a category without a rule was removed').toBe(
      true,
    );
  });

  test('keeps a recently active torrent within maxInactiveDays while removing a control', async () => {
    test.setTimeout(90_000);

    testRuleIds.push(
      await addSeedingRule(token, clientId, {
        name: 'max inactive days guard',
        categories: ['guard-inactive'],
        maxSeedTime: 0,
        maxInactiveDays: 1,
      }),
    );
    const keep = await addTorrent('inactive-keep', 'guard-inactive');
    const control = await addTorrent('inactive-control', CONTROL_CATEGORY);

    await runJob(token, 'DownloadCleaner');
    expect(await isTorrentPresent(qbit, control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isTorrentPresent(qbit, keep.infoHash), 'the recently active torrent was removed').toBe(true);
  });
});
