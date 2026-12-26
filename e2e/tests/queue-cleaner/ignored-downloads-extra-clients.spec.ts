import { join, resolve } from 'node:path';
import { rmSync } from 'node:fs';
import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { DownloadClientStubs } from '../helpers/mocks';
import type { Mapping } from '../helpers/mocks';
import {
  cleanupQueueCheckEnvironment,
  configureQuietQueueCleaner,
  eventsFor,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubArrQueue,
  stubQbitMock,
  uniqueHash,
  waitForEventCount,
} from '../helpers/queue-check';
import { buildFolderTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared, writeFileShared } from '../helpers/shared-volume';
import { RTorrentDriver } from '../helpers/torrent-clients/rtorrent';
import { farFutureCron, test, expect, TEST_CONFIG } from '../fixtures/base';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const rtorrent = new RTorrentDriver();

let token: string;
let admin: CleanuparrApi;

async function deleteRules(): Promise<void> {
  for (const kind of ['slow', 'stall'] as const) {
    const rules = await (await admin.queueCleaner.listRules(kind)).json();
    for (const rule of rules ?? []) {
      await admin.queueCleaner.deleteRule(kind, (rule as { id: string }).id);
    }
  }
}

async function createStallRule(): Promise<void> {
  const res = await admin.queueCleaner.createRule('stall', {
    name: `extra-ignored-stall-${Date.now()}`,
    enabled: true,
    maxStrikes: 3,
    privacyType: 'Both',
    contentType: 'All',
    minCompletionPercentage: 0,
    maxCompletionPercentage: 100,
    deletePrivateTorrentsFromClient: false,
    changeCategory: false,
    resetStrikesOnProgress: false,
    minimumProgress: null,
  });
  expect(res.status, await res.text()).toBeLessThan(300);
}

async function cleanup(baselineQc: Record<string, unknown>): Promise<void> {
  await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
  await deleteRules().catch(() => undefined);
  await cleanupQueueCheckEnvironment(admin).catch(() => undefined);
}

function amuleDownload(hash: string, categoryIndex: number, status = 'downloading'): Record<string, unknown> {
  return {
    hash,
    name: `amule-${hash.slice(0, 6)}`,
    size_bytes: 100_000,
    completed_bytes: 50_000,
    speed_bytes_per_second: 0,
    status,
    category_index: categoryIndex,
    sources: { total: 0, unavailable: 0 },
    progress: { percent: 50 },
  };
}

function amuleStubs(downloads: Record<string, unknown>[]): Mapping[] {
  return [
    { request: { method: 'GET', urlPath: '/api/v1/health' }, response: { status: 200, jsonBody: { status: 'ok', ec_connected: true, snapshot_ready: true } } },
    { request: { method: 'GET', urlPath: '/api/v1/version' }, response: { status: 200, jsonBody: { amuleapi_version: '3.2.0' } } },
    { request: { method: 'POST', urlPath: '/api/v1/auth/login' }, response: { status: 200, jsonBody: { token: 'tok', role: 'admin', expires_at: 4_000_000_000 } } },
    { request: { method: 'GET', urlPath: '/api/v1/downloads' }, response: { status: 200, jsonBody: { downloads, total: downloads.length } } },
    {
      request: { method: 'GET', urlPath: '/api/v1/categories' },
      response: {
        status: 200,
        jsonBody: {
          categories: [
            { index: 0, name: 'ignored-cat', save_path: '/downloads/ignored' },
            { index: 1, name: 'normal', save_path: '/downloads/normal' },
          ],
          total: 2,
        },
      },
    },
  ];
}

test.describe.serial('Ignored downloads for remaining clients and general list', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
  });

  test('rTorrent matches category and leaves the ignored stalled torrent alone', async ({ mocks }) => {
    test.setTimeout(120_000);
    const baselineQc = await admin.queueCleaner.getJsonConfig();
    const slug = `ignored-rt-${Date.now().toString(36)}`;
    const hostDir = join(HOST_DOWNLOADS, 'rtorrent', slug);
    let ignoredHash = uniqueHash();
    let controlHash = uniqueHash();
    try {
      await rtorrent.ready();
      await rtorrent.clearAllTorrents();
      resetDirectory(hostDir);
      mkdirShared(hostDir);
      const ignoredFx = buildFolderTorrent(hostDir, 'rt-ignored');
      rmSync(ignoredFx.contentPath, { recursive: true, force: true });
      await rtorrent.addSeedingTorrent({
        metainfo: ignoredFx.metainfo,
        savePath: `/downloads/${slug}`,
        category: 'ignored-cat',
        name: ignoredFx.name,
        infoHash: ignoredFx.infoHash,
      });
      const controlFx = buildFolderTorrent(hostDir, 'rt-control');
      rmSync(controlFx.contentPath, { recursive: true, force: true });
      await rtorrent.addSeedingTorrent({
        metainfo: controlFx.metainfo,
        savePath: `/downloads/${slug}`,
        category: 'normal',
        name: controlFx.name,
        infoHash: controlFx.infoHash,
      });
      ignoredHash = ignoredFx.infoHash;
      controlHash = controlFx.infoHash;
      await expect
        .poll(async () => {
          const list = await rtorrent.listTorrents();
          if (list.length !== 2) { return false; }
          const states = await Promise.all(list.map((t) => rtorrent.getState(t.hash)));
          return states.every((state) => state === 1);
        }, { message: 'rTorrent never registered both torrents', timeout: 30_000 })
        .toBe(true);

      const clientName = `rtorrent-ignored-${Date.now()}`;
      await setupQueueCheckEnvironment(admin, {
        clientName,
        client: buildDownloadClientPayload('rtorrent', {
          name: clientName,
          host: rtorrent.cleanuparrHost,
          username: rtorrent.username ?? '',
          password: rtorrent.password ?? '',
        }),
      });
      await configureQuietQueueCleaner(admin, { ignoredDownloads: ['ignored-cat'] });
      await createStallRule();
      await stubArrQueue(mocks, [
        { id: 4201, title: 'rt-ignored', downloadId: ignoredHash, seriesId: 1, episodeId: 1 },
        { id: 4202, title: 'rt-control', downloadId: controlHash, seriesId: 1, episodeId: 2 },
      ]);

      for (let run = 0; run < 3; run++) {
        await runJob(token, 'QueueCleaner');
      }
      await waitForEventCount(admin, 'StalledStrike', controlHash, 3);
      await expect
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 4202), {
          message: 'the rTorrent control was never removed',
          timeout: 30_000,
        })
        .toBe(true);

      expect(await eventsFor(admin, 'StalledStrike', ignoredHash), 'the ignored rTorrent torrent must not be struck')
        .toHaveLength(0);
      expect((await queueDeletes(mocks.arr)).some((call) => call.id === 4201)).toBe(false);
    } finally {
      await rtorrent.clearAllTorrents().catch(() => undefined);
      rmSync(hostDir, { recursive: true, force: true });
      await cleanup(baselineQc);
    }
  });

  test('SABnzbd matches category on history jobs', async ({ mocks }) => {
    test.setTimeout(60_000);
    const baselineQc = await admin.queueCleaner.getJsonConfig();
    const clientName = `sab-ignored-${Date.now()}`;
    try {
      await setupQueueCheckEnvironment(admin, {
        clientName,
        client: buildDownloadClientPayload('sabnzbd', {
          name: clientName,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          apiKey: 'e2e-key',
        }),
      });
      await configureQuietQueueCleaner(admin, { ignoredDownloads: ['ignored-cat'] });
      await mocks.downloadClient.stub(DownloadClientStubs.sabQueueStub([]));
      await mocks.downloadClient.stub(DownloadClientStubs.sabHistoryStub([
        { nzo_id: 'SAB-IGNORED-CAT', status: 'Failed', fail_message: 'Download failed', category: 'ignored-cat' },
        { nzo_id: 'SAB-CONTROL-CAT', status: 'Failed', fail_message: 'Download failed', category: 'normal' },
      ]));
      await stubArrQueue(mocks, [
        { id: 4211, title: 'sab-ignored', downloadId: 'SAB-IGNORED-CAT', seriesId: 1, episodeId: 11, protocol: 'usenet' },
        { id: 4212, title: 'sab-control', downloadId: 'SAB-CONTROL-CAT', seriesId: 1, episodeId: 12, protocol: 'usenet' },
      ]);

      await runJob(token, 'QueueCleaner');
      await expect
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 4212), {
          message: 'the SAB control job was never removed',
          timeout: 30_000,
        })
        .toBe(true);
      expect((await queueDeletes(mocks.arr)).some((call) => call.id === 4211), 'the ignored SAB category must be skipped')
        .toBe(false);
    } finally {
      await cleanup(baselineQc);
    }
  });

  test('aMule matches category and leaves the ignored stalled download alone', async ({ mocks }) => {
    test.setTimeout(60_000);
    const baselineQc = await admin.queueCleaner.getJsonConfig();
    const clientName = `amule-ignored-${Date.now()}`;
    const ignoredHash = uniqueHash();
    const controlHash = uniqueHash();
    try {
      await setupQueueCheckEnvironment(admin, {
        clientName,
        client: buildDownloadClientPayload('amule', {
          name: clientName,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          password: 'admin',
        }),
      });
      await configureQuietQueueCleaner(admin, { ignoredDownloads: ['ignored-cat'] });
      await createStallRule();
      await mocks.downloadClient.stubMany(amuleStubs([
        amuleDownload(ignoredHash, 0),
        amuleDownload(controlHash, 1),
      ]));
      await stubArrQueue(mocks, [
        { id: 4221, title: 'amule-ignored', downloadId: ignoredHash, seriesId: 1, episodeId: 21 },
        { id: 4222, title: 'amule-control', downloadId: controlHash, seriesId: 1, episodeId: 22 },
      ]);

      for (let run = 0; run < 3; run++) {
        await runJob(token, 'QueueCleaner');
      }
      await waitForEventCount(admin, 'StalledStrike', controlHash, 3);
      await expect
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 4222), {
          message: 'the aMule control was never removed',
          timeout: 30_000,
        })
        .toBe(true);
      expect(await eventsFor(admin, 'StalledStrike', ignoredHash), 'the ignored aMule download must not be struck')
        .toHaveLength(0);
      expect((await queueDeletes(mocks.arr)).some((call) => call.id === 4221)).toBe(false);
    } finally {
      await cleanup(baselineQc);
    }
  });

  test('Malware Blocker honours the General ignored list', async ({ mocks }) => {
    test.setTimeout(60_000);
    const baselineQc = await admin.queueCleaner.getJsonConfig();
    const baselineGeneral = await admin.general.getJsonConfig();
    const baselineMB = await admin.malwareBlocker.getJsonConfig();
    const ignoredHash = uniqueHash();
    const controlHash = uniqueHash();
    const blocklistRel = `malware-blocker/general-ignored-${Date.now()}.txt`;
    const blocklistHost = resolve(HOST_DOWNLOADS, blocklistRel);
    const clientName = `qbit-mb-general-${Date.now()}`;
    try {
      mkdirShared(resolve(HOST_DOWNLOADS, 'malware-blocker'));
      writeFileShared(blocklistHost, '*.exe\n');
      await admin.general.updateConfig({ ...baselineGeneral, ignoredDownloads: ['ignored-cat'] });
      await setupQueueCheckEnvironment(admin, { clientName });
      await stubQbitMock(mocks.downloadClient, [
        { hash: ignoredHash, name: 'mb-general-ignored', progress: 0.5, category: 'ignored-cat', files: [{ name: 'installer.exe' }] },
        { hash: controlHash, name: 'mb-general-control', progress: 0.5, category: 'normal', files: [{ name: 'installer.exe' }] },
      ]);
      await stubArrQueue(mocks, [
        { id: 4231, title: 'mb-general-ignored', downloadId: ignoredHash, seriesId: 1, episodeId: 31 },
        { id: 4232, title: 'mb-general-control', downloadId: controlHash, seriesId: 1, episodeId: 32 },
      ]);
      const mbCurrent = await admin.malwareBlocker.getJsonConfig();
      const update = await admin.malwareBlocker.updateConfig({
        ...mbCurrent,
        enabled: true,
        cronExpression: farFutureCron(),
        useAdvancedScheduling: true,
        deleteIfAnyFileBlocked: true,
        ignorePrivate: false,
        deletePrivate: true,
        processNoContentId: false,
        ignoredDownloads: [],
        sonarr: { ...((mbCurrent.sonarr as Record<string, unknown>) ?? {}), enabled: true, blocklistType: 'Blacklist', blocklistPath: `/e2e-downloads/${blocklistRel}` },
        radarr: { ...((mbCurrent.radarr as Record<string, unknown>) ?? {}), enabled: false },
        lidarr: { ...((mbCurrent.lidarr as Record<string, unknown>) ?? {}), enabled: false },
        readarr: { ...((mbCurrent.readarr as Record<string, unknown>) ?? {}), enabled: false },
        whisparr: { ...((mbCurrent.whisparr as Record<string, unknown>) ?? {}), enabled: false },
        sportarr: { ...((mbCurrent.sportarr as Record<string, unknown>) ?? {}), enabled: false },
        lazyLibrarian: { ...((mbCurrent.lazyLibrarian as Record<string, unknown>) ?? {}), enabled: false },
        chaptarr: { ...((mbCurrent.chaptarr as Record<string, unknown>) ?? {}), enabled: false },
      });
      expect(update.ok, await update.text()).toBe(true);

      await runJob(token, 'MalwareBlocker');
      await expect
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 4232), {
          message: 'the non-ignored malware control was never removed',
          timeout: 30_000,
        })
        .toBe(true);
      expect((await queueDeletes(mocks.arr)).some((call) => call.id === 4231), 'the General ignored category must be skipped')
        .toBe(false);
    } finally {
      await admin.general.updateConfig(baselineGeneral).catch(() => undefined);
      await admin.malwareBlocker.updateConfig(baselineMB).catch(() => undefined);
      await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
      await cleanupQueueCheckEnvironment(admin).catch(() => undefined);
      rmSync(blocklistHost, { force: true });
    }
  });
});
