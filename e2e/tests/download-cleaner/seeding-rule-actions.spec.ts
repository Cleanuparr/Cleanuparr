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
  triggerJob,
} from '../helpers/app-api';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { buildFolderTorrent, GeneratedTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { farFutureCron } from '../helpers/test-config';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const SLUG = 'qbittorrent-seeding-actions';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const DEAD_ANNOUNCE = 'http://tracker.invalid/announce';

const qbit = new QBittorrentDriver();

interface CleanerConfigSnapshot {
  enabled: boolean;
  cronExpression: string;
  useAdvancedScheduling: boolean;
  ignoredDownloads: string[];
}

test.describe.serial('Seeding rule actions', () => {
  let token: string;
  let clientId: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  const ruleIds: string[] = [];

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
      name: 'qBittorrent seeding rule actions e2e',
      typeName: qbit.typeName,
      host: qbit.cleanuparrHost,
      username: qbit.username ?? '',
      password: qbit.password ?? '',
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
    for (const id of ruleIds.splice(0)) {
      await deleteSeedingRule(token, id).catch(() => {});
    }
  });

  test.afterAll(async () => {
    await qbit.clearAllTorrents().catch(() => {});
    for (const id of ruleIds) {
      await deleteSeedingRule(token, id).catch(() => {});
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

  async function addRule(payload: Record<string, unknown>): Promise<string> {
    const res = await createSeedingRule(token, clientId, payload);
    expect(res.status, `createSeedingRule ${String(payload.name)}: ${res.status}`).toBe(201);
    const id = (await res.json()).id as string;
    ruleIds.push(id);
    return id;
  }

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

  async function isPresent(infoHash: string): Promise<boolean> {
    const want = infoHash.toLowerCase();
    return (await qbit.listTorrents()).some((t) => t.hash.toLowerCase() === want);
  }

  test('deleteSourceFiles false removes the torrent and keeps its files', async () => {
    test.setTimeout(120_000);

    await addRule({
      name: 'keep source files',
      categories: ['keep-source'],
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
      deleteSourceFiles: false,
    });
    const torrent = await addSeeding('keep-source-files', 'keep-source');

    const trig = await triggerJob(token, 'DownloadCleaner');
    expect(trig.ok, `triggerJob: ${trig.status}`).toBe(true);
    await expect
      .poll(() => isPresent(torrent.infoHash), {
        message: 'the torrent with deleteSourceFiles false survived',
        timeout: 45_000,
        intervals: [500],
      })
      .toBe(false);

    expect(existsSync(torrent.contentPath), 'the torrent data was removed').toBe(true);
    expect(existsSync(join(torrent.contentPath, 'data.bin')), 'the torrent file was removed').toBe(true);
  });

  test('the lower-priority rule wins when two rules match a torrent', async () => {
    test.setTimeout(120_000);

    const baseRule = {
      trackerPatterns: [],
      tagsAny: [],
      tagsAll: [],
      privacyType: 'Both',
      maxRatio: -1,
      minSeedTime: 0,
      maxSeedTime: 0,
      minSeeders: 0,
      maxInactiveDays: -1,
    };
    await addRule({
      ...baseRule,
      name: 'delete first',
      categories: ['prio-delete'],
      priority: 1,
      action: 'Delete',
      deleteSourceFiles: true,
    });
    await addRule({
      ...baseRule,
      name: 'stop second',
      categories: ['prio-delete'],
      priority: 2,
      action: 'Stop',
      deleteSourceFiles: false,
    });
    await addRule({
      ...baseRule,
      name: 'stop first',
      categories: ['prio-stop'],
      priority: 3,
      action: 'Stop',
      deleteSourceFiles: false,
    });
    await addRule({
      ...baseRule,
      name: 'delete second',
      categories: ['prio-stop'],
      priority: 4,
      action: 'Delete',
      deleteSourceFiles: true,
    });

    const deleteFirst = await addSeeding('priority-delete', 'prio-delete');
    const stopFirst = await addSeeding('priority-stop', 'prio-stop');

    const trig = await triggerJob(token, 'DownloadCleaner');
    expect(trig.ok, `triggerJob: ${trig.status}`).toBe(true);

    await expect
      .poll(() => qbit.isStopped(stopFirst.infoHash), {
        message: 'the stop-first torrent was not stopped',
        timeout: 45_000,
        intervals: [500],
      })
      .toBe(true);
    await expect
      .poll(() => isPresent(deleteFirst.infoHash), {
        message: 'the delete-first torrent was not removed',
        timeout: 45_000,
        intervals: [500],
      })
      .toBe(false);

    expect(await isPresent(stopFirst.infoHash), 'the stop-first torrent was removed').toBe(true);
    expect(existsSync(stopFirst.contentPath), 'the stop-first torrent data was removed').toBe(true);
    expect(existsSync(deleteFirst.contentPath), 'the delete-first torrent data was kept').toBe(false);
  });
});
