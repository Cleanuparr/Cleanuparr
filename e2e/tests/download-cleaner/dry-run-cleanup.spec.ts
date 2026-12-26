import { test, expect } from '@playwright/test';
import { existsSync } from 'node:fs';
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
  updateUnlinkedConfig,
  getGeneralConfig,
  updateGeneralConfig,
  triggerJob,
} from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { buildFolderTorrent, GeneratedTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { farFutureCron } from '../helpers/test-config';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const SLUG = 'qbittorrent-dry-run';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const SEED_CATEGORY = 'dry-seed';
const UNLINKED_CATEGORY = 'dry-unlinked';
const TARGET_CATEGORY = 'cleanuparr-dry-target';
const DEAD_ANNOUNCE = 'http://tracker.invalid/announce';

const qbit = new QBittorrentDriver();

interface CleanerConfigSnapshot {
  enabled: boolean;
  cronExpression: string;
  useAdvancedScheduling: boolean;
  ignoredDownloads: string[];
}

interface EventRow {
  itemHash?: string;
  isDryRun?: boolean;
  oldCategory?: string;
  newCategory?: string;
}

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

    previousGeneral = await getGeneralConfig(token);
    await updateGeneralConfig(token, { ...previousGeneral, dryRun: false });

    mkdirShared(HOST_SLUG);
    await qbit.ready();
    await qbit.clearAllTorrents();

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent dry run e2e',
      typeName: qbit.typeName,
      host: qbit.cleanuparrHost,
      username: qbit.username ?? '',
      password: qbit.password ?? '',
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: '/e2e-downloads/qbittorrent',
    });
    expect(createRes.status).toBeGreaterThanOrEqual(200);
    expect(createRes.status).toBeLessThan(300);
    clientId = (await createRes.json()).id;
  });

  test.beforeEach(async () => {
    await qbit.clearAllTorrents();
    resetDirectory(HOST_SLUG);
    mkdirShared(HOST_SLUG);
  });

  test.afterEach(async () => {
    await qbit.clearAllTorrents().catch(() => {});
    if (ruleId) {
      await deleteSeedingRule(token, ruleId).catch(() => {});
      ruleId = undefined;
    }
    if (previousGeneral) {
      await updateGeneralConfig(token, previousGeneral).catch(() => {});
    }
  });

  test.afterAll(async () => {
    await qbit.clearAllTorrents().catch(() => {});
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
    if (previousGeneral) {
      await updateGeneralConfig(token, previousGeneral).catch(() => {});
    }
  });

  async function addSeeding(name: string, category: string): Promise<GeneratedTorrent> {
    const fx = buildFolderTorrent(HOST_SLUG, name, 32_768, DEAD_ANNOUNCE);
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
    return fx;
  }

  async function eventsFor(eventType: string, infoHash: string): Promise<EventRow[]> {
    const res = await api.events.list({ eventType, page: 1, pageSize: 500 });
    expect(res.status, 'events query failed').toBe(200);
    const body = (await res.json()) as { items?: EventRow[] };
    const want = infoHash.toLowerCase();
    return (body.items ?? []).filter((e) => (e.itemHash ?? '').toLowerCase() === want);
  }

  test('records dry run events without deleting a torrent or changing a category', async () => {
    test.setTimeout(120_000);

    const ruleRes = await createSeedingRule(token, clientId, {
      name: 'dry run delete rule',
      categories: [SEED_CATEGORY],
      trackerPatterns: [],
      tagsAny: [],
      tagsAll: [],
      privacyType: 'Both',
      maxRatio: -1,
      minSeedTime: 0,
      maxSeedTime: 0,
      minSeeders: 0,
      maxInactiveDays: -1,
      action: 'Delete',
      deleteSourceFiles: true,
    });
    expect(ruleRes.status).toBe(201);
    ruleId = (await ruleRes.json()).id as string;

    const unlinkedRes = await updateUnlinkedConfig(token, clientId, {
      enabled: true,
      targetCategory: TARGET_CATEGORY,
      useTag: false,
      recheckHardLinksBeforeCleanup: false,
      ignoredRootDirs: [],
      categories: [UNLINKED_CATEGORY],
    });
    expect(unlinkedRes.ok, `updateUnlinkedConfig: ${unlinkedRes.status}`).toBe(true);

    const seed = await addSeeding('dry-seed-torrent', SEED_CATEGORY);
    const unlinked = await addSeeding('dry-unlinked-torrent', UNLINKED_CATEGORY);

    await updateGeneralConfig(token, { ...(previousGeneral as Record<string, unknown>), dryRun: true });

    const trig = await triggerJob(token, 'DownloadCleaner');
    expect(trig.ok, `triggerJob: ${trig.status}`).toBe(true);

    await expect
      .poll(
        async () => {
          const cleaned = await eventsFor('DownloadCleaned', seed.infoHash);
          const changed = await eventsFor('CategoryChanged', unlinked.infoHash);
          return cleaned.length > 0 && changed.length > 0;
        },
        {
          message: 'the dry run events were not recorded',
          timeout: 45_000,
          intervals: [500],
        },
      )
      .toBe(true);

    const cleaned = await eventsFor('DownloadCleaned', seed.infoHash);
    const changed = await eventsFor('CategoryChanged', unlinked.infoHash);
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
