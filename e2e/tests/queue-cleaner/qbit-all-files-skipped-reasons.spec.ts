import { join, resolve } from 'node:path';
import { rmSync } from 'node:fs';
import { CleanuparrApi } from '../helpers/api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import {
  cleanupQueueCheckEnvironment,
  eventsFor,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubArrQueue,
  waitForEventCount,
} from '../helpers/queue-check';
import { DEAD_ANNOUNCE } from '../helpers/download-cleaner';
import { buildFolderTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { farFutureCron, test, expect } from '../fixtures/base';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const SLUG = `qbit-skip-reason-${Date.now().toString(36)}`;
const HOST_DIR = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);

const qbit = new QBittorrentDriver();

let baselineQc: Record<string, unknown>;
let token: string;
let admin: CleanuparrApi;

test.describe.serial('qBittorrent all-files-skipped removal reasons', () => {
  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();

    await qbit.ready();
    await qbit.clearAllTorrents();
    resetDirectory(HOST_DIR);

    const clientName = `qbit-skip-reason-${Date.now()}`;
    await setupQueueCheckEnvironment(admin, {
      clientName,
      client: buildDownloadClientPayload('qbittorrent', {
        name: clientName,
        host: qbit.cleanuparrHost,
        username: qbit.username ?? '',
        password: qbit.password ?? '',
      }),
    });

    const res = await admin.queueCleaner.updateConfig({
      ...baselineQc,
      cronExpression: farFutureCron(),
      useAdvancedScheduling: true,
      ignoredDownloads: [],
      downloadingMetadataMaxStrikes: 0,
      failedImport: { ...(baselineQc.failedImport as Record<string, unknown>), maxStrikes: 0 },
    });
    expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
    await qbit.clearAllTorrents().catch(() => undefined);
    rmSync(HOST_DIR, { recursive: true, force: true });
  });

  test('never-downloaded all-skipped torrent reports AllFilesSkippedByQBit and a skipped download reports AllFilesSkipped', async ({ mocks }) => {
    const neverName = `qbit-never-downloaded-${Date.now().toString(36)}`;
    const never = buildFolderTorrent(HOST_DIR, neverName, 32_768, DEAD_ANNOUNCE);
    await qbit.addSeedingTorrent({
      metainfo: never.metainfo,
      savePath: `/downloads/${SLUG}`,
      category: '',
      infoHash: never.infoHash,
    });
    await expect
      .poll(() => qbit.getState(never.infoHash), { message: 'the control never seeded', timeout: 30_000 })
      .toMatch(/^(uploading|stalledUP|forcedUP)$/);
    await qbit.setFilePriority(never.infoHash, 0, 0);
    await expect.poll(() => qbit.getFilePriorities(never.infoHash)).toEqual([0]);

    const skippedName = `qbit-user-skipped-${Date.now().toString(36)}`;
    const skipped = buildFolderTorrent(HOST_DIR, skippedName, 32_768, DEAD_ANNOUNCE);
    rmSync(skipped.contentPath, { recursive: true, force: true });
    await qbit.addStalledTorrent({
      metainfo: skipped.metainfo,
      savePath: `/downloads/${SLUG}`,
      category: '',
    });
    await expect
      .poll(async () => (await qbit.listTorrents()).some((t) => t.hash.toLowerCase() === skipped.infoHash.toLowerCase()), {
        message: 'the incomplete torrent never registered',
        timeout: 30_000,
      })
      .toBe(true);
    await qbit.setFilePriority(skipped.infoHash, 0, 0);
    await expect.poll(() => qbit.getFilePriorities(skipped.infoHash)).toEqual([0]);

    await stubArrQueue(mocks, [
      { id: 3101, title: skippedName, downloadId: skipped.infoHash, seriesId: 3, episodeId: 31 },
      { id: 3102, title: neverName, downloadId: never.infoHash, seriesId: 3, episodeId: 32 },
    ]);

    await runJob(token, 'QueueCleaner');
    await expect
      .poll(async () => {
        const ids = (await queueDeletes(mocks.arr)).map((call) => call.id);
        return ids.includes(3101) && ids.includes(3102);
      }, { message: 'both all-files-skipped torrents should be removed', timeout: 30_000 })
      .toBe(true);
    const deletes = await queueDeletes(mocks.arr);
    expect(deletes.find((call) => call.id === 3101)?.removeFromClient).toBe(true);
    expect(deletes.find((call) => call.id === 3102)?.removeFromClient).toBe(true);

    await waitForEventCount(admin, 'QueueItemDeleted', skipped.infoHash, 1);
    await waitForEventCount(admin, 'QueueItemDeleted', never.infoHash, 1);
    const skippedEvents = await eventsFor(admin, 'QueueItemDeleted', skipped.infoHash);
    const neverEvents = await eventsFor(admin, 'QueueItemDeleted', never.infoHash);
    expect(skippedEvents[0].deleteReason, 'a user-skipped download was reported as skipped by qBittorrent').toBe(
      'AllFilesSkipped',
    );
    expect(neverEvents[0].deleteReason, 'a never-downloaded download did not report the qBittorrent reason').toBe(
      'AllFilesSkippedByQBit',
    );
  });
});
