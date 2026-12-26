import { rmSync } from 'node:fs';
import { basename, join, resolve } from 'node:path';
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
import { buildFolderTorrent, buildSingleFileTorrent } from '../helpers/torrent-fixtures';
import { mkdirShared, writeFileShared } from '../helpers/shared-volume';
import { DelugeDriver } from '../helpers/torrent-clients/deluge';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { TransmissionDriver } from '../helpers/torrent-clients/transmission';
import { UTorrentDriver } from '../helpers/torrent-clients/utorrent';
import { farFutureCron, test, expect } from '../fixtures/base';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const UTORRENT_DOWNLOADS = join(HOST_DOWNLOADS, 'utorrent');
const qbit = new QBittorrentDriver();
const transmission = new TransmissionDriver();
const deluge = new DelugeDriver();
const utorrent = new UTorrentDriver();

interface AddedTorrent {
  name: string;
  infoHash: string;
}

test.describe.serial('Queue Cleaner ignored downloads across clients', () => {
  let baselineQc: Record<string, unknown>;
  let token: string;
  let admin: CleanuparrApi;
  const cleanupPaths: string[] = [];
  const id = Date.now().toString(36);
  const qbitSlug = `ignored-qb-${id}`;
  const delugeSlug = `ignored-dl-${id}`;
  const qbitHost = join(HOST_DOWNLOADS, 'qbittorrent', qbitSlug);
  const delugeHost = join(HOST_DOWNLOADS, 'deluge', delugeSlug);
  const otherAnnounce = 'http://other-tracker.invalid/announce';

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();

    for (const driver of [qbit, transmission, deluge, utorrent]) {
      await driver.ready();
      await driver.clearAllTorrents();
    }
    mkdirShared(qbitHost);
    mkdirShared(delugeHost);
    mkdirShared(UTORRENT_DOWNLOADS);
    cleanupPaths.push(qbitHost, delugeHost);

    const qbitName = `qbit-ignored-match-${id}`;
    await setupQueueCheckEnvironment(admin, {
      clientName: qbitName,
      client: buildDownloadClientPayload('qbittorrent', {
        name: qbitName,
        host: qbit.cleanuparrHost,
        username: qbit.username ?? '',
        password: qbit.password ?? '',
      }),
    });
    for (const [typeName, host, username, password] of [
      ['transmission', transmission.cleanuparrHost, transmission.username, transmission.password],
      ['deluge', deluge.cleanuparrHost, deluge.username ?? '', deluge.password],
      ['utorrent', utorrent.cleanuparrHost, utorrent.username, utorrent.password],
    ] as const) {
      const created = await admin.downloadClient.create(
        buildDownloadClientPayload(typeName, { name: `${typeName}-ignored-match-${id}`, host, username, password }),
      );
      expect(created.status).toBeLessThan(300);
    }
  });

  test.afterEach(async () => {
    await admin.queueCleaner.updateConfig(baselineQc);
    for (const driver of [qbit, transmission, deluge, utorrent]) {
      await driver.clearAllTorrents().catch(() => undefined);
    }
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
    for (const driver of [qbit, transmission, deluge, utorrent]) {
      await driver.clearAllTorrents().catch(() => undefined);
    }
    for (const path of cleanupPaths) {
      rmSync(path, { recursive: true, force: true });
    }
  });

  async function setQueueCleaner(ignored: string[]): Promise<void> {
    const res = await admin.queueCleaner.updateConfig({
      ...baselineQc,
      cronExpression: farFutureCron(),
      useAdvancedScheduling: true,
      ignoredDownloads: ignored,
      processNoContentId: false,
      downloadingMetadataMaxStrikes: 0,
      failedImport: { ...(baselineQc.failedImport as Record<string, unknown>), maxStrikes: 0 },
    });
    expect(res.ok, `queue cleaner config update: ${res.status}`).toBe(true);
  }

  async function assertIgnored(
    ignored: AddedTorrent[],
    control: AddedTorrent,
    mocks: Parameters<typeof stubArrQueue>[0],
    baseId: number,
  ): Promise<void> {
    await stubArrQueue(mocks, [
      ...ignored.map((torrent, index) => ({
        id: baseId + index,
        title: torrent.name,
        downloadId: torrent.infoHash,
        seriesId: 7,
        episodeId: baseId + index,
      })),
      { id: baseId + ignored.length, title: control.name, downloadId: control.infoHash, seriesId: 7, episodeId: baseId + ignored.length },
    ]);
    await runJob(token, 'QueueCleaner');
    const controlId = baseId + ignored.length;
    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === controlId), {
        message: 'the not-ignored control name was never removed',
        timeout: 30_000,
      })
      .toBe(true);
    const deletes = await queueDeletes(mocks.arr);
    expect(deletes.find((call) => call.id === controlId)?.removeFromClient).toBe(true);
    for (const [index, torrent] of ignored.entries()) {
      expect(
        deletes.some((call) => call.id === baseId + index),
        `the ignored torrent ${torrent.name} was removed`,
      ).toBe(false);
      expect(await eventsFor(admin, 'QueueItemDeleted', torrent.infoHash)).toHaveLength(0);
    }
    await waitForEventCount(admin, 'QueueItemDeleted', control.infoHash, 1);
  }

  test('qBittorrent matches category, tag and tracker domain and not torrent name', async ({ mocks }) => {
    const idLocal = `${id}-qb`;
    const ignoredCat = `ign-cat-${idLocal}`;
    const ignoredTag = `ign-tag-${idLocal}`;
    const trackerDomain = `ign-tracker-${idLocal}.invalid`;
    const trackerAnnounce = `http://${trackerDomain}/announce`;
    const controlName = `ign-name-${idLocal}-control`;
    const ignored: AddedTorrent[] = [];

    const addQbit = async (
      name: string,
      announce: string,
      category: string,
      tag?: string,
    ): Promise<AddedTorrent> => {
      const fx = buildFolderTorrent(qbitHost, name, 32_768, announce);
      await qbit.addSeedingTorrent({
        metainfo: fx.metainfo,
        savePath: `/downloads/${qbitSlug}`,
        category,
        infoHash: fx.infoHash,
      });
      await expect
        .poll(() => qbit.getState(fx.infoHash), { message: `${name} never seeded`, timeout: 30_000 })
        .toMatch(/^(queuedUP|uploading|stalledUP|forcedUP)$/);
      if (tag) {
        await qbit.addTag(fx.infoHash, tag);
        await expect
          .poll(async () => (await qbit.getTorrentTags(fx.infoHash)).map((value) => value.toLowerCase()))
          .toContain(tag.toLowerCase());
      }
      await qbit.setFilePriority(fx.infoHash, 0, 0);
      await expect.poll(() => qbit.getFilePriorities(fx.infoHash)).toEqual([0]);
      return { name, infoHash: fx.infoHash };
    };

    ignored.push(await addQbit(`cat-${idLocal}`, otherAnnounce, ignoredCat));
    ignored.push(await addQbit(`trk-${idLocal}`, trackerAnnounce, `normal-${idLocal}`));
    ignored.push(await addQbit(`tag-${idLocal}`, otherAnnounce, `normal-${idLocal}`, ignoredTag));
    const control = await addQbit(controlName, otherAnnounce, `normal-${idLocal}`);

    await setQueueCleaner([ignoredCat, ignoredTag, trackerDomain, controlName]);
    await assertIgnored(ignored, control, mocks, 4100);
  });

  test('Transmission matches category and tracker domain and not torrent name', async ({ mocks }) => {
    const idLocal = `${id}-tr`;
    const ignoredCat = `ign-cat-${idLocal}`;
    const trackerDomain = `ign-tracker-${idLocal}.invalid`;
    const trackerAnnounce = `http://${trackerDomain}/announce`;
    const controlName = `ign-name-${idLocal}-control`;
    const ignored: AddedTorrent[] = [];

    const addTransmission = async (name: string, announce: string, dirName: string): Promise<AddedTorrent> => {
      const dir = join(HOST_DOWNLOADS, 'transmission', dirName);
      mkdirShared(dir);
      cleanupPaths.push(dir);
      const fx = buildFolderTorrent(dir, name, 32_768, announce);
      await transmission.addSeedingTorrent({
        metainfo: fx.metainfo,
        savePath: `/downloads/${dirName}`,
        category: dirName,
        infoHash: fx.infoHash,
      });
      await expect
        .poll(async () => (await transmission.listTorrents()).some((t) => t.hash.toLowerCase() === fx.infoHash.toLowerCase()), {
          message: `${name} never registered`,
          timeout: 30_000,
        })
        .toBe(true);
      await transmission.setFilesUnwanted(fx.infoHash, [0]);
      await expect.poll(() => transmission.getFilePriorities(fx.infoHash)).toEqual([0]);
      return { name, infoHash: fx.infoHash };
    };

    ignored.push(await addTransmission(`cat-${idLocal}`, otherAnnounce, ignoredCat));
    ignored.push(await addTransmission(`trk-${idLocal}`, trackerAnnounce, `tr-normal-${idLocal}`));
    const control = await addTransmission(controlName, otherAnnounce, `tr-name-${idLocal}`);

    await setQueueCleaner([ignoredCat, trackerDomain, controlName]);
    await assertIgnored(ignored, control, mocks, 4200);
  });

  test('Deluge matches category and tracker domain and not torrent name', async ({ mocks }) => {
    const idLocal = `${id}-dl`;
    const ignoredCat = `ign-cat-${idLocal}`;
    const trackerDomain = `ign-tracker-${idLocal}.invalid`;
    const trackerAnnounce = `http://${trackerDomain}/announce`;
    const controlName = `ign-name-${idLocal}-control`;
    const ignored: AddedTorrent[] = [];

    const addDeluge = async (name: string, announce: string, category: string): Promise<AddedTorrent> => {
      const fx = buildFolderTorrent(delugeHost, name, 32_768, announce);
      await deluge.addSeedingTorrent({
        metainfo: fx.metainfo,
        savePath: `/downloads/${delugeSlug}`,
        category,
        name: fx.name,
        infoHash: fx.infoHash,
        seedMode: false,
      });
      await expect
        .poll(() => deluge.getTorrentState(fx.infoHash), { message: `${name} never seeded`, timeout: 30_000 })
        .toBe('Seeding');
      await deluge.setFilePriorities(fx.infoHash, [0]);
      await expect
        .poll(() => deluge.getTorrentFileTreePriorities(fx.infoHash), {
          message: `${name} priorities were not reported as skipped`,
          timeout: 30_000,
        })
        .toEqual([0]);
      return { name, infoHash: fx.infoHash };
    };

    ignored.push(await addDeluge(`cat-${idLocal}`, otherAnnounce, ignoredCat));
    ignored.push(await addDeluge(`trk-${idLocal}`, trackerAnnounce, `normal-${idLocal}`));
    const control = await addDeluge(controlName, otherAnnounce, `normal-${idLocal}`);

    await setQueueCleaner([ignoredCat, trackerDomain, controlName]);
    await assertIgnored(ignored, control, mocks, 4300);
  });

  test('uTorrent matches category and tracker domain and not torrent name', async ({ mocks }) => {
    const idLocal = `${id}-ut`;
    const ignoredCat = `ign-cat-${idLocal}`;
    const trackerDomain = `ign-tracker-${idLocal}.invalid`;
    const trackerAnnounce = `http://${trackerDomain}/announce`;
    const controlName = `ign-name-${idLocal}-control`;
    const ignored: AddedTorrent[] = [];

    const addUTorrent = async (name: string, announce: string, category: string): Promise<AddedTorrent> => {
      const fx = buildFolderTorrent(UTORRENT_DOWNLOADS, name, 32_768, announce);
      cleanupPaths.push(fx.contentPath);
      await utorrent.addSeedingTorrent({
        metainfo: fx.metainfo,
        savePath: '/downloads',
        category,
        name: fx.name,
        infoHash: fx.infoHash,
      });
      await expect
        .poll(async () => (await utorrent.listTorrents()).some((t) => t.hash.toLowerCase() === fx.infoHash.toLowerCase()), {
          message: `${name} never registered`,
          timeout: 30_000,
        })
        .toBe(true);
      await expect
        .poll(() => utorrent.getTorrentLabel(fx.infoHash), { message: `${name} label never applied`, timeout: 30_000 })
        .toBe(category);
      await expect
        .poll(async () => (await utorrent.getFilePriorities(fx.infoHash)).length, {
          message: `${name} files never listed`,
          timeout: 30_000,
        })
        .toBeGreaterThan(0);
      await utorrent.setFilePriority(fx.infoHash, 0, 0);
      await expect.poll(() => utorrent.getFilePriorities(fx.infoHash)).toEqual([0]);
      return { name, infoHash: fx.infoHash };
    };

    ignored.push(await addUTorrent(`cat-${idLocal}`, otherAnnounce, ignoredCat));
    ignored.push(await addUTorrent(`trk-${idLocal}`, trackerAnnounce, `normal-${idLocal}`));
    const control = await addUTorrent(controlName, otherAnnounce, `normal-${idLocal}`);

    await setQueueCleaner([ignoredCat, trackerDomain, controlName]);
    await assertIgnored(ignored, control, mocks, 4400);
  });
});

test.describe.serial('Malware Blocker ignored download found across clients', () => {
  let token: string;
  let admin: CleanuparrApi;
  let originalConfig: Record<string, unknown> | undefined;
  let blocklistHostPath: string | undefined;
  const dirs: string[] = [];

  test.afterAll(async () => {
    if (originalConfig) {
      await admin?.malwareBlocker.updateConfig(originalConfig).catch(() => undefined);
    }
    if (admin) {
      await cleanupQueueCheckEnvironment(admin).catch(() => undefined);
    }
    await qbit.clearAllTorrents().catch(() => undefined);
    await transmission.clearAllTorrents().catch(() => undefined);
    for (const dir of dirs) {
      rmSync(dir, { recursive: true, force: true });
    }
    if (blocklistHostPath) {
      rmSync(blocklistHostPath, { force: true });
    }
  });

  test('ignored in qBittorrent is found there and does not fall through to Transmission', async ({ mocks }) => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });

    const id = Date.now().toString(36);
    const qbitSlug = `mb-ign-qb-${id}`;
    const trSlug = `mb-ign-tr-${id}`;
    const qbitHost = join(HOST_DOWNLOADS, 'qbittorrent', qbitSlug);
    const trHost = join(HOST_DOWNLOADS, 'transmission', trSlug);
    mkdirShared(qbitHost);
    mkdirShared(trHost);
    dirs.push(qbitHost, trHost);

    const fileName = `ignored-installer-${id}.exe`;
    const qbitFx = buildSingleFileTorrent(qbitHost, fileName, 32_768);
    const trFx = buildSingleFileTorrent(trHost, fileName, 32_768);
    expect(trFx.infoHash).toBe(qbitFx.infoHash);
    const controlFx = buildSingleFileTorrent(trHost, `control-installer-${id}.exe`, 32_768);

    const blocklistName = `ignored-match-blocklist-${id}.txt`;
    blocklistHostPath = join(HOST_DOWNLOADS, blocklistName);
    writeFileShared(blocklistHostPath, '*.exe\n');

    await cleanupQueueCheckEnvironment(admin);
    await qbit.ready();
    await transmission.ready();
    await qbit.clearAllTorrents();
    await transmission.clearAllTorrents();

    const qbitName = `qbit-mb-ignored-${id}`;
    await setupQueueCheckEnvironment(admin, {
      clientName: qbitName,
      client: buildDownloadClientPayload('qbittorrent', {
        name: qbitName,
        host: qbit.cleanuparrHost,
        username: qbit.username ?? '',
        password: qbit.password ?? '',
        downloadDirectorySource: '/downloads',
        downloadDirectoryTarget: '/e2e-downloads/qbittorrent',
      }),
    });
    const trCreate = await admin.downloadClient.create(
      buildDownloadClientPayload('transmission', {
        name: `transmission-mb-ignored-${id}`,
        host: transmission.cleanuparrHost,
        username: transmission.username,
        password: transmission.password,
        downloadDirectorySource: '/downloads',
        downloadDirectoryTarget: '/e2e-downloads/transmission',
      }),
    );
    expect(trCreate.status).toBeLessThan(300);

    await qbit.addSeedingTorrent({
      metainfo: qbitFx.metainfo,
      savePath: `/downloads/${qbitSlug}`,
      category: 'ignored-cat',
      infoHash: qbitFx.infoHash,
    });
    await expect
      .poll(() => qbit.getState(qbitFx.infoHash), { message: 'the qBittorrent torrent never seeded', timeout: 30_000 })
      .toMatch(/^(queuedUP|uploading|stalledUP|forcedUP)$/);

    for (const [fixture, hash] of [
      [trFx, trFx.infoHash],
      [controlFx, controlFx.infoHash],
    ] as const) {
      await transmission.addSeedingTorrent({
        metainfo: fixture.metainfo,
        savePath: `/downloads/${trSlug}`,
        category: trSlug,
        infoHash: hash,
      });
    }
    await expect
      .poll(async () => (await transmission.getTorrentInfo(trFx.infoHash)).status, {
        message: 'the Transmission ignored torrent never seeded',
        timeout: 30_000,
      })
      .toBe(6);
    await expect
      .poll(async () => (await transmission.getTorrentInfo(controlFx.infoHash)).status, {
        message: 'the Transmission control torrent never seeded',
        timeout: 30_000,
      })
      .toBe(6);

    originalConfig = await admin.malwareBlocker.getJsonConfig();
    const res = await admin.malwareBlocker.updateConfig({
      ...originalConfig,
      enabled: true,
      useAdvancedScheduling: true,
      cronExpression: farFutureCron(),
      deleteIfAnyFileBlocked: false,
      ignorePrivate: false,
      deletePrivate: true,
      processNoContentId: false,
      ignoredDownloads: ['ignored-cat'],
      sonarr: {
        ...((originalConfig.sonarr as Record<string, unknown>) ?? {}),
        enabled: true,
        blocklistPath: `/e2e-downloads/${basename(blocklistHostPath)}`,
        blocklistType: 'Blacklist',
      },
    });
    expect(res.ok, `malware blocker config update: ${res.status}`).toBe(true);

    await stubArrQueue(mocks, [
      { id: 9201, title: 'ignored-common', downloadId: qbitFx.infoHash, seriesId: 9, episodeId: 91 },
      { id: 9202, title: 'control-malware', downloadId: controlFx.infoHash, seriesId: 9, episodeId: 92 },
    ]);

    await runJob(token, 'MalwareBlocker');

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 9202), {
        message: 'the malware control was not removed',
        timeout: 30_000,
      })
      .toBe(true);
    const deletes = await queueDeletes(mocks.arr);
    expect(deletes.some((call) => call.id === 9201), 'the ignored download fell through to the other client')
      .toBe(false);
    expect((await qbit.getFilePriorities(qbitFx.infoHash)).every((priority) => priority > 0)).toBe(true);
    expect((await transmission.getFilePriorities(trFx.infoHash)).every((priority) => priority > 0)).toBe(true);
  });
});
