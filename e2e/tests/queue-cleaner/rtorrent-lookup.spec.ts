import { join, resolve } from 'node:path';
import { rmSync } from 'node:fs';
import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import {
  cleanupQueueCheckEnvironment,
  configureQuietQueueCleaner,
  eventsFor,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubArrQueue,
  uniqueHash,
  waitForEventCount,
} from '../helpers/queue-check';
import { buildFolderTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { RTorrentDriver } from '../helpers/torrent-clients/rtorrent';
import { test, expect } from '../fixtures/base';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const rtorrent = new RTorrentDriver();

let token: string;
let admin: CleanuparrApi;

async function waitForDownloading(hash: string): Promise<void> {
  await expect
    .poll(
      async () => [await rtorrent.getComplete(hash), await rtorrent.getState(hash), await rtorrent.getIsActive(hash)],
      { message: 'rTorrent never reported an active, incomplete download', timeout: 60_000 },
    )
    .toEqual([0, 1, 1]);
}

async function createStallRule(): Promise<string> {
  const res = await admin.queueCleaner.createRule('stall', {
    name: `rtorrent-lookup-stall-${Date.now()}`,
    enabled: true,
    maxStrikes: 3,
    privacyType: 'Both',
    contentType: 'All',
    minCompletionPercentage: 0,
    maxCompletionPercentage: 100,
    deletePrivateTorrentsFromClient: true,
    changeCategory: false,
    resetStrikesOnProgress: false,
    minimumProgress: null,
  });
  const body = await res.text();
  expect(res.status, body).toBeLessThan(300);
  return (JSON.parse(body) as { id: string }).id;
}

async function createClient(): Promise<void> {
  const clientName = `rtorrent-lookup-${Date.now()}`;
  await setupQueueCheckEnvironment(admin, {
    clientName,
    client: buildDownloadClientPayload('rtorrent', {
      name: clientName,
      host: rtorrent.cleanuparrHost,
      username: rtorrent.username ?? '',
      password: rtorrent.password ?? '',
    }),
  });
  await configureQuietQueueCleaner(admin);
}

test.describe.serial('rTorrent queue lookups', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
  });

  test('stalled torrent reaches max strikes and requests removal from the client', async ({ mocks }) => {
    test.setTimeout(180_000);
    const baselineQc = await admin.queueCleaner.getJsonConfig();
    const slug = `rt-lookup-stall-${Date.now().toString(36)}`;
    const hostDir = join(HOST_DOWNLOADS, 'rtorrent', slug);
    let ruleId: string | undefined;
    try {
      await rtorrent.ready();
      await rtorrent.clearAllTorrents();
      resetDirectory(hostDir);
      mkdirShared(hostDir);
      const fx = buildFolderTorrent(hostDir, 'rt-lookup-stall');
      rmSync(fx.contentPath, { recursive: true, force: true });
      await rtorrent.addSeedingTorrent({
        metainfo: fx.metainfo,
        savePath: `/downloads/${slug}`,
        category: 'rt-lookup',
        name: fx.name,
        infoHash: fx.infoHash,
      });
      await waitForDownloading(fx.infoHash);

      await createClient();
      ruleId = await createStallRule();
      await stubArrQueue(mocks, [
        { id: 4301, title: fx.name, downloadId: fx.infoHash, seriesId: 5, episodeId: 51 },
      ]);

      for (let run = 0; run < 3; run++) {
        await runJob(token, 'QueueCleaner');
      }

      await waitForEventCount(admin, 'StalledStrike', fx.infoHash, 3);
      await expect
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 4301), {
          message: 'the rTorrent download was never removed from the arr queue',
          timeout: 30_000,
        })
        .toBe(true);
      const removal = (await queueDeletes(mocks.arr)).find((call) => call.id === 4301);
      expect(removal?.removeFromClient, 'the stalled rTorrent download must be removed from the client').toBe(true);
    } finally {
      await rtorrent.clearAllTorrents().catch(() => undefined);
      if (ruleId) {
        await admin.queueCleaner.deleteRule('stall', ruleId).catch(() => undefined);
      }
      rmSync(hostDir, { recursive: true, force: true });
      await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
      await cleanupQueueCheckEnvironment(admin).catch(() => undefined);
    }
  });

  test('unknown hash leaves rTorrent untouched and causes no error', async ({ mocks }) => {
    test.setTimeout(120_000);
    const baselineQc = await admin.queueCleaner.getJsonConfig();
    const slug = `rt-lookup-unknown-${Date.now().toString(36)}`;
    const hostDir = join(HOST_DOWNLOADS, 'rtorrent', slug);
    const unknownHash = uniqueHash();
    let ruleId: string | undefined;
    try {
      await rtorrent.ready();
      await rtorrent.clearAllTorrents();
      resetDirectory(hostDir);
      mkdirShared(hostDir);
      const control = buildFolderTorrent(hostDir, 'rt-lookup-control');
      await rtorrent.addSeedingTorrent({
        metainfo: control.metainfo,
        savePath: `/downloads/${slug}`,
        category: 'rt-control',
        name: control.name,
        infoHash: control.infoHash,
      });
      await expect
        .poll(async () => {
          const list = await rtorrent.listTorrents();
          return list.length === 1 && (await rtorrent.getComplete(control.infoHash)) === 1;
        }, { message: 'rTorrent never registered the control torrent', timeout: 60_000 })
        .toBe(true);

      await createClient();
      ruleId = await createStallRule();
      await stubArrQueue(mocks, [
        { id: 4311, title: 'rt-unknown', downloadId: unknownHash, seriesId: 5, episodeId: 61 },
      ]);

      await runJob(token, 'QueueCleaner');

      expect(await queueDeletes(mocks.arr), 'an unknown hash must not remove anything').toHaveLength(0);
      expect(await eventsFor(admin, 'StalledStrike', unknownHash), 'an unknown hash must not be struck').toHaveLength(0);
      const torrents = await rtorrent.listTorrents();
      expect(torrents.map((t) => t.hash.toLowerCase()), 'rTorrent must keep its torrents untouched').toEqual([
        control.infoHash.toLowerCase(),
      ]);
      expect(await rtorrent.getLabel(control.infoHash), 'the control torrent label must stay unchanged').toBe('rt-control');
    } finally {
      await rtorrent.clearAllTorrents().catch(() => undefined);
      if (ruleId) {
        await admin.queueCleaner.deleteRule('stall', ruleId).catch(() => undefined);
      }
      rmSync(hostDir, { recursive: true, force: true });
      await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
      await cleanupQueueCheckEnvironment(admin).catch(() => undefined);
    }
  });
});
