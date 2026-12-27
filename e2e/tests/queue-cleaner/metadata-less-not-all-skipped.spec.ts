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
  uniqueHash,
} from '../helpers/queue-check';
import { DEAD_ANNOUNCE } from '../helpers/download-cleaner';
import { buildFolderTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { DelugeDriver } from '../helpers/torrent-clients/deluge';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { TransmissionDriver } from '../helpers/torrent-clients/transmission';
import { farFutureCron, test, expect } from '../fixtures/base';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const SLUG = `metadata-less-${Date.now().toString(36)}`;

const qbit = new QBittorrentDriver();
const transmission = new TransmissionDriver();
const deluge = new DelugeDriver();

let baselineQc: Record<string, unknown>;
let token: string;
let admin: CleanuparrApi;

function hostDir(client: 'qbittorrent' | 'transmission' | 'deluge'): string {
  return join(HOST_DOWNLOADS, client, SLUG);
}

async function hasTorrent(
  driver: { listTorrents(): Promise<Array<{ hash: string }>> },
  infoHash: string,
): Promise<boolean> {
  return (await driver.listTorrents()).some((t) => t.hash.toLowerCase() === infoHash.toLowerCase());
}

test.describe.serial('Queue Cleaner metadata-less torrents', () => {
  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();

    await qbit.ready();
    await transmission.ready();
    await deluge.ready();
    await qbit.clearAllTorrents();
    await transmission.clearAllTorrents();
    await deluge.clearAllTorrents();
    resetDirectory(hostDir('qbittorrent'));
    resetDirectory(hostDir('transmission'));
    resetDirectory(hostDir('deluge'));

    const qName = `qbit-metadata-less-${Date.now()}`;
    await setupQueueCheckEnvironment(admin, {
      clientName: qName,
      client: buildDownloadClientPayload('qbittorrent', {
        name: qName,
        host: qbit.cleanuparrHost,
        username: qbit.username ?? '',
        password: qbit.password ?? '',
      }),
    });
    for (const [typeName, host, username, password] of [
      ['transmission', transmission.cleanuparrHost, transmission.username, transmission.password],
      ['deluge', deluge.cleanuparrHost, deluge.username ?? '', deluge.password],
    ] as const) {
      const created = await admin.downloadClient.create(
        buildDownloadClientPayload(typeName, {
          name: `${typeName}-metadata-less-${Date.now()}`,
          host,
          username,
          password,
        }),
      );
      expect(created.status).toBeLessThan(300);
    }

    const res = await admin.queueCleaner.updateConfig({
      ...baselineQc,
      cronExpression: farFutureCron(),
      useAdvancedScheduling: true,
      ignoredDownloads: [],
      downloadingMetadataMaxStrikes: 0,
      failedImport: { ...(baselineQc.failedImport as Record<string, unknown>), maxStrikes: 0 },
    });
    expect(res.ok, `queue cleaner config update: ${res.status}`).toBe(true);
  });

  test.afterEach(async () => {
    await qbit.clearAllTorrents().catch(() => undefined);
    await transmission.clearAllTorrents().catch(() => undefined);
    await deluge.clearAllTorrents().catch(() => undefined);
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
    await qbit.clearAllTorrents().catch(() => undefined);
    await transmission.clearAllTorrents().catch(() => undefined);
    await deluge.clearAllTorrents().catch(() => undefined);
    for (const client of ['qbittorrent', 'transmission', 'deluge'] as const) {
      rmSync(hostDir(client), { recursive: true, force: true });
    }
  });

  test('qBittorrent: a metadata-less magnet survives while an all-files-skipped control is removed', async ({ mocks }) => {
    const hash = uniqueHash();
    const title = `qbit-no-metadata-${Date.now().toString(36)}`;
    await qbit.addMagnet({
      magnetUri: `magnet:?xt=urn:btih:${hash}&dn=${encodeURIComponent(title)}`,
      savePath: `/downloads/${SLUG}`,
      category: '',
    });
    await expect
      .poll(() => qbit.getState(hash), { message: 'qBittorrent never entered metadata download', timeout: 30_000 })
      .toMatch(/^(forced)?metaDL$/);

    const controlName = `qbit-skipped-control-${Date.now().toString(36)}`;
    const control = buildFolderTorrent(hostDir('qbittorrent'), controlName, 32_768, DEAD_ANNOUNCE);
    await qbit.addSeedingTorrent({
      metainfo: control.metainfo,
      savePath: `/downloads/${SLUG}`,
      category: 'metadata-control',
      infoHash: control.infoHash,
    });
    await expect
      .poll(() => qbit.getState(control.infoHash), { message: 'the control never seeded', timeout: 30_000 })
      .toMatch(/^(queuedUP|uploading|stalledUP|forcedUP)$/);
    await qbit.setFilePriority(control.infoHash, 0, 0);
    await expect.poll(() => qbit.getFilePriorities(control.infoHash)).toEqual([0]);

    await stubArrQueue(mocks, [
      { id: 3001, title, downloadId: hash, seriesId: 1, episodeId: 1 },
      { id: 3002, title: controlName, downloadId: control.infoHash, seriesId: 1, episodeId: 2 },
    ]);

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 3002), {
        message: 'the all-files-skipped control was not removed',
        timeout: 30_000,
      })
      .toBe(true);

    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 3001), 'the metadata-less magnet was removed')
      .toBe(false);
    expect(await eventsFor(admin, 'DownloadingMetadataStrike', hash), 'a disabled metadata strike must not fire')
      .toHaveLength(0);
    expect(await hasTorrent(qbit, hash), 'the metadata-less magnet left the client').toBe(true);
  });

  test('Transmission: a metadata-less magnet survives while an all-files-skipped control is removed', async ({ mocks }) => {
    const hash = uniqueHash();
    const title = `transmission-no-metadata-${Date.now().toString(36)}`;
    await transmission.addMagnet({
      magnetUri: `magnet:?xt=urn:btih:${hash}&dn=${encodeURIComponent(title)}`,
      savePath: `/downloads/${SLUG}`,
    });
    await expect
      .poll(() => hasTorrent(transmission, hash), { message: 'Transmission never registered the magnet', timeout: 30_000 })
      .toBe(true);
    await expect
      .poll(() => transmission.getFilePriorities(hash), { message: 'the magnet resolved metadata unexpectedly', timeout: 5_000 })
      .toEqual([]);

    const controlName = `transmission-skipped-control-${Date.now().toString(36)}`;
    const control = buildFolderTorrent(hostDir('transmission'), controlName, 32_768, DEAD_ANNOUNCE);
    await transmission.addSeedingTorrent({
      metainfo: control.metainfo,
      savePath: `/downloads/${SLUG}`,
      category: 'metadata-control',
      infoHash: control.infoHash,
    });
    await expect
      .poll(() => hasTorrent(transmission, control.infoHash), { message: 'the control never registered', timeout: 30_000 })
      .toBe(true);
    await transmission.setFilesUnwanted(control.infoHash, [0]);
    await expect.poll(() => transmission.getFilePriorities(control.infoHash)).toEqual([0]);

    await stubArrQueue(mocks, [
      { id: 3011, title, downloadId: hash, seriesId: 1, episodeId: 11 },
      { id: 3012, title: controlName, downloadId: control.infoHash, seriesId: 1, episodeId: 12 },
    ]);

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 3012), {
        message: 'the all-files-skipped control was not removed',
        timeout: 30_000,
      })
      .toBe(true);

    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 3011), 'the metadata-less magnet was removed')
      .toBe(false);
    expect(await eventsFor(admin, 'DownloadingMetadataStrike', hash), 'a disabled metadata strike must not fire')
      .toHaveLength(0);
    expect(await hasTorrent(transmission, hash), 'the metadata-less magnet left the client').toBe(true);
  });

  test('Deluge: a metadata-less magnet survives while an all-files-skipped control is removed', async ({ mocks }) => {
    const hash = uniqueHash();
    const title = `deluge-no-metadata-${Date.now().toString(36)}`;
    await deluge.addMagnet({
      magnetUri: `magnet:?xt=urn:btih:${hash}&dn=${encodeURIComponent(title)}`,
      savePath: `/downloads/${SLUG}`,
    });
    await expect
      .poll(() => hasTorrent(deluge, hash), { message: 'Deluge never registered the magnet', timeout: 30_000 })
      .toBe(true);

    const controlName = `deluge-skipped-control-${Date.now().toString(36)}`;
    mkdirShared(hostDir('deluge'));
    const control = buildFolderTorrent(hostDir('deluge'), controlName, 32_768, DEAD_ANNOUNCE);
    await deluge.addSeedingTorrent({
      metainfo: control.metainfo,
      savePath: `/downloads/${SLUG}`,
      category: 'metadata-control',
      name: control.name,
      infoHash: control.infoHash,
      seedMode: false,
    });
    await expect
      .poll(() => deluge.getTorrentState(control.infoHash), { message: 'the control never seeded', timeout: 30_000 })
      .toBe('Seeding');
    await deluge.setFilePriorities(control.infoHash, [0]);
    await expect
      .poll(() => deluge.getTorrentFileTreePriorities(control.infoHash), {
        message: 'Deluge did not report the file priorities as skipped',
        timeout: 30_000,
      })
      .toEqual([0]);

    await stubArrQueue(mocks, [
      { id: 3021, title, downloadId: hash, seriesId: 1, episodeId: 21 },
      { id: 3022, title: controlName, downloadId: control.infoHash, seriesId: 1, episodeId: 22 },
    ]);

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 3022), {
        message: 'the all-files-skipped control was not removed',
        timeout: 30_000,
      })
      .toBe(true);

    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 3021), 'the metadata-less magnet was removed')
      .toBe(false);
    expect(await eventsFor(admin, 'DownloadingMetadataStrike', hash), 'a disabled metadata strike must not fire')
      .toHaveLength(0);
    expect(await hasTorrent(deluge, hash), 'the metadata-less magnet left the client').toBe(true);
  });
});
