import { test, expect } from '@playwright/test';
import { join, resolve } from 'node:path';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  updateDownloadCleanerConfig,
  getDownloadCleanerConfig,
  createSeedingRule,
  deleteSeedingRule,
  runJob,
} from '../helpers/app-api';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { buildFolderTorrent, GeneratedTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { farFutureCron } from '../helpers/test-config';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const SLUG = 'qbittorrent-seeding-guards';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const CONTROL_CATEGORY = 'guard-control';
const DEAD_ANNOUNCE = 'http://tracker.invalid/announce';
const ALIVE_ANNOUNCE = 'http://127.0.0.1:6969/announce';

const qbit = new QBittorrentDriver();

interface RuleOverrides {
  tagsAll?: string[];
  privacyType?: 'Public' | 'Private' | 'Both';
  maxRatio?: number;
  minSeedTime?: number;
  maxSeedTime?: number;
  minSeeders?: number;
  deleteSourceFiles?: boolean;
}

interface CleanerConfigSnapshot {
  enabled: boolean;
  cronExpression: string;
  useAdvancedScheduling: boolean;
  ignoredDownloads: string[];
}

test.describe.serial('Seeding rule guards', () => {
  let token: string;
  let clientId: string;
  let controlRuleId: string;
  let previousCleaner: CleanerConfigSnapshot;
  const testRuleIds: string[] = [];

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();
    for (const client of await listDownloadClients(token)) {
      await deleteDownloadClient(token, client.id);
    }

    const current = await (await getDownloadCleanerConfig(token)).json();
    previousCleaner = {
      enabled: current.enabled,
      cronExpression: current.cronExpression || '0 0 * * * ?',
      useAdvancedScheduling: current.useAdvancedScheduling ?? false,
      ignoredDownloads: current.ignoredDownloads ?? [],
    };
    await updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: farFutureCron(),
      useAdvancedScheduling: true,
      ignoredDownloads: [],
    });

    mkdirShared(HOST_SLUG);
    await qbit.ready();
    await qbit.clearAllTorrents();

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent seeding rule guards e2e',
      typeName: qbit.typeName,
      host: qbit.cleanuparrHost,
      username: qbit.username ?? '',
      password: qbit.password ?? '',
    });
    expect(createRes.status).toBeGreaterThanOrEqual(200);
    expect(createRes.status).toBeLessThan(300);
    clientId = (await createRes.json()).id;

    controlRuleId = await createRule('guard control', [CONTROL_CATEGORY], { maxSeedTime: 0 });
  });

  test.beforeEach(async () => {
    await qbit.clearAllTorrents();
    resetDirectory(HOST_SLUG);
    mkdirShared(HOST_SLUG);
  });

  test.afterEach(async () => {
    await qbit.clearAllTorrents().catch(() => {});
    for (const id of testRuleIds.splice(0)) {
      await deleteSeedingRule(token, id).catch(() => {});
    }
  });

  test.afterAll(async () => {
    await qbit.clearAllTorrents().catch(() => {});
    for (const id of testRuleIds) {
      await deleteSeedingRule(token, id).catch(() => {});
    }
    if (controlRuleId) {
      await deleteSeedingRule(token, controlRuleId).catch(() => {});
    }
    if (clientId) {
      await deleteDownloadClient(token, clientId).catch(() => {});
    }
    if (previousCleaner) {
      await updateDownloadCleanerConfig(token, {
        enabled: previousCleaner.enabled,
        cronExpression: previousCleaner.cronExpression,
        useAdvancedScheduling: previousCleaner.useAdvancedScheduling,
        ignoredDownloads: previousCleaner.ignoredDownloads,
      }).catch(() => {});
    }
  });

  async function createRule(name: string, categories: string[], overrides: RuleOverrides = {}): Promise<string> {
    const res = await createSeedingRule(token, clientId, {
      name,
      categories,
      trackerPatterns: [],
      tagsAny: [],
      tagsAll: overrides.tagsAll ?? [],
      privacyType: overrides.privacyType ?? 'Both',
      maxRatio: overrides.maxRatio ?? -1,
      minSeedTime: overrides.minSeedTime ?? 0,
      maxSeedTime: overrides.maxSeedTime ?? 0,
      minSeeders: overrides.minSeeders ?? 0,
      maxInactiveDays: -1,
      action: 'Delete',
      deleteSourceFiles: overrides.deleteSourceFiles ?? true,
    });
    expect(res.status, `createSeedingRule ${name}: ${res.status}`).toBe(201);
    return (await res.json()).id as string;
  }

  async function addSeeding(
    name: string,
    category: string,
    announce: string,
    options: { tags?: string[]; isPrivate?: boolean } = {},
  ): Promise<GeneratedTorrent> {
    mkdirShared(HOST_SLUG);
    const fx = buildFolderTorrent(HOST_SLUG, name, 32_768, announce, options.isPrivate ?? true);
    await qbit.addSeedingTorrent({
      metainfo: fx.metainfo,
      savePath: CLIENT_SAVE_PATH,
      category,
      infoHash: fx.infoHash,
    });
    await expect
      .poll(() => qbit.getState(fx.infoHash), {
        message: `${name} never started seeding`,
        timeout: 30_000,
        intervals: [500],
      })
      .toMatch(/^(uploading|stalledUP|forcedUP)$/);
    for (const tag of options.tags ?? []) {
      await qbit.addTag(fx.infoHash, tag);
    }
    if (options.tags && options.tags.length > 0) {
      await expect
        .poll(async () => (await qbit.getTorrentTags(fx.infoHash)).map((t) => t.toLowerCase()).sort(), {
          message: `${name} tags never appeared`,
          timeout: 15_000,
          intervals: [500],
        })
        .toEqual(options.tags.map((t) => t.toLowerCase()).sort());
    }
    return fx;
  }

  async function isPresent(infoHash: string): Promise<boolean> {
    const want = infoHash.toLowerCase();
    return (await qbit.listTorrents()).some((t) => t.hash.toLowerCase() === want);
  }

  test('keeps a torrent below minSeeders while removing a control above it', async () => {
    test.setTimeout(90_000);

    testRuleIds.push(await createRule('min seeders guard', ['guard-min-seeders'], { minSeeders: 1, maxSeedTime: 0 }));
    const keep = await addSeeding('min-seeders-keep', 'guard-min-seeders', DEAD_ANNOUNCE);
    const control = await addSeeding('min-seeders-control', 'guard-min-seeders', ALIVE_ANNOUNCE);

    await qbit.forceStart(control.infoHash);
    await expect
      .poll(async () => (await qbit.getSwarmSeeds(control.infoHash)) ?? 0, {
        message: 'the live control torrent never reported a seeder',
        timeout: 30_000,
        intervals: [500],
      })
      .toBeGreaterThanOrEqual(1);

    await runJob(token, 'DownloadCleaner');
    expect(await isPresent(control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isPresent(keep.infoHash), 'the torrent below minSeeders was removed').toBe(true);
  });

  test('keeps a torrent whose ratio is not reached while removing a control', async () => {
    test.setTimeout(90_000);

    testRuleIds.push(await createRule('ratio guard', ['guard-ratio'], { maxRatio: 5, maxSeedTime: -1 }));
    const keep = await addSeeding('ratio-keep', 'guard-ratio', DEAD_ANNOUNCE);
    const control = await addSeeding('ratio-control', CONTROL_CATEGORY, DEAD_ANNOUNCE);

    await runJob(token, 'DownloadCleaner');
    expect(await isPresent(control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isPresent(keep.infoHash), 'the torrent below maxRatio was removed').toBe(true);
  });

  test('keeps a torrent below minSeedTime even when the ratio is reached', async () => {
    test.setTimeout(90_000);

    testRuleIds.push(
      await createRule('min seed time guard', ['guard-min-time'], { maxRatio: 0, minSeedTime: 1, maxSeedTime: -1 }),
    );
    const keep = await addSeeding('min-time-keep', 'guard-min-time', DEAD_ANNOUNCE);
    const control = await addSeeding('min-time-control', CONTROL_CATEGORY, DEAD_ANNOUNCE);

    await runJob(token, 'DownloadCleaner');
    expect(await isPresent(control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isPresent(keep.infoHash), 'the torrent below minSeedTime was removed').toBe(true);
  });

  test('keeps a torrent whose max seed time is not reached while removing a control', async () => {
    test.setTimeout(90_000);

    testRuleIds.push(
      await createRule('max seed time guard', ['guard-max-time'], { maxRatio: -1, maxSeedTime: 24 }),
    );
    const keep = await addSeeding('max-time-keep', 'guard-max-time', DEAD_ANNOUNCE);
    const control = await addSeeding('max-time-control', CONTROL_CATEGORY, DEAD_ANNOUNCE);

    await runJob(token, 'DownloadCleaner');
    expect(await isPresent(control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isPresent(keep.infoHash), 'the torrent below maxSeedTime was removed').toBe(true);
  });

  test('keeps a private torrent under a public rule while removing a public control', async () => {
    test.setTimeout(90_000);

    testRuleIds.push(await createRule('privacy guard', ['guard-privacy'], { privacyType: 'Public', maxSeedTime: 0 }));
    const keep = await addSeeding('privacy-keep', 'guard-privacy', DEAD_ANNOUNCE, { isPrivate: true });
    const control = await addSeeding('privacy-control', 'guard-privacy', ALIVE_ANNOUNCE, { isPrivate: false });

    await runJob(token, 'DownloadCleaner');
    expect(await isPresent(control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isPresent(keep.infoHash), 'the private torrent matched a public-only rule').toBe(true);
  });

  test('keeps a torrent missing a required tag while removing a fully tagged control', async () => {
    test.setTimeout(90_000);

    testRuleIds.push(
      await createRule('tags all guard', ['guard-tags'], { tagsAll: ['alpha', 'beta'], maxSeedTime: 0 }),
    );
    const keep = await addSeeding('tags-keep', 'guard-tags', DEAD_ANNOUNCE, { tags: ['alpha'] });
    const control = await addSeeding('tags-control', 'guard-tags', DEAD_ANNOUNCE, { tags: ['alpha', 'beta'] });

    await runJob(token, 'DownloadCleaner');
    expect(await isPresent(control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isPresent(keep.infoHash), 'the torrent missing a tagsAll entry was removed').toBe(true);
  });

  test('keeps a torrent whose category has no rule while removing a control', async () => {
    test.setTimeout(90_000);

    const keep = await addSeeding('unruled-keep', 'guard-unruled', DEAD_ANNOUNCE);
    const control = await addSeeding('unruled-control', CONTROL_CATEGORY, DEAD_ANNOUNCE);

    await runJob(token, 'DownloadCleaner');
    expect(await isPresent(control.infoHash), 'the control torrent survived the cleanup cycle').toBe(false);
    expect(await isPresent(keep.infoHash), 'the torrent in a category without a rule was removed').toBe(true);
  });
});
