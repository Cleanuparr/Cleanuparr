import { existsSync, rmSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { loginAndGetToken, createDownloadClient, runJob } from '../helpers/app-api';
import {
  CleanerConfigSnapshot,
  HOST_DOWNLOADS,
  addSeedingRule,
  clearDownloadClients,
  deleteClient,
  deleteRule,
  enableDownloadCleaner,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { buildFolderTorrent } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { TransmissionDriver } from '../helpers/torrent-clients/transmission';
import { test, expect } from '@playwright/test';

const ANNOUNCE = 'http://127.0.0.1:6969/announce';
const qbit = new QBittorrentDriver();
const transmission = new TransmissionDriver();

test.describe.serial('Transmission seeding ratio rule', () => {
  let token: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  let clientId: string | undefined;
  let ruleId: string | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await qbit.ready();
    await transmission.ready();
    await qbit.clearAllTorrents();
    await transmission.clearAllTorrents();
    mkdirShared(HOST_DOWNLOADS);
  });

  test.afterEach(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => transmission.clearAllTorrents(),
      () => deleteRule(token, ruleId),
      () => deleteClient(token, clientId),
    ]);
    clientId = undefined;
    ruleId = undefined;
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [() => restoreDownloadCleaner(token, previousCleaner)]);
  });

  test('matches a maxRatio rule using the ratio Transmission reports', async () => {
    test.setTimeout(180_000);

    const id = Date.now().toString(36);
    const qbitSlug = `ratio-peer-${id}`;
    const trSlug = `ratio-target-${id}`;
    const name = `ratio-torrent-${id}`;
    const qbitHostDir = join(HOST_DOWNLOADS, 'qbittorrent', qbitSlug);
    const qbitDownloadDir = join(HOST_DOWNLOADS, 'qbittorrent', `${qbitSlug}-dl`);
    const trHostDir = join(HOST_DOWNLOADS, 'transmission', trSlug);
    mkdirShared(trHostDir);

    const fx = buildFolderTorrent(qbitHostDir, name, 32_768, ANNOUNCE, false);
    await qbit.addSeedingTorrent({
      metainfo: fx.metainfo,
      savePath: `/downloads/${qbitSlug}`,
      category: 'ratio-peer',
      infoHash: fx.infoHash,
    });
    await expect
      .poll(() => qbit.getState(fx.infoHash), { message: 'qBittorrent never started seeding', timeout: 30_000 })
      .toMatch(/^(uploading|stalledUP|forcedUP)$/);
    await qbit.forceStart(fx.infoHash);

    await transmission.addSeedingTorrent({
      metainfo: fx.metainfo,
      savePath: `/downloads/${trSlug}`,
      category: trSlug,
      infoHash: fx.infoHash,
    });
    const downloadedFile = join(trHostDir, name, 'data.bin');
    await expect
      .poll(() => existsSync(downloadedFile) && statSync(downloadedFile).size === 32_768, {
        message: 'Transmission never downloaded the torrent from qBittorrent',
        timeout: 60_000,
        intervals: [500],
      })
      .toBe(true);

    await qbit.deleteTorrent(fx.infoHash);
    rmSync(join(qbitHostDir, name), { recursive: true, force: true });
    mkdirShared(qbitDownloadDir);
    await qbit.addStalledTorrent({
      metainfo: fx.metainfo,
      savePath: `/downloads/${qbitSlug}-dl`,
      category: 'ratio-downloader',
    });
    await expect
      .poll(async () => (await qbit.listTorrents()).some((t) => t.hash.toLowerCase() === fx.infoHash.toLowerCase()), {
        message: 'qBittorrent never re-added the torrent as a downloader',
        timeout: 30_000,
      })
      .toBe(true);
    await qbit.forceStart(fx.infoHash);
    await expect
      .poll(async () => (await transmission.getTorrentInfo(fx.infoHash)).uploadRatio ?? 0, {
        message: 'Transmission never uploaded enough to report a positive ratio',
        timeout: 60_000,
        intervals: [500],
      })
      .toBeGreaterThanOrEqual(0.5);

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: `Transmission ratio ${id}`,
      typeName: transmission.typeName,
      host: transmission.cleanuparrHost,
      username: transmission.username,
      password: transmission.password,
    });
    expect(createRes.status, await createRes.text()).toBeLessThan(300);
    clientId = (await createRes.json()).id;
    ruleId = await addSeedingRule(token, clientId!, {
      name: `transmission ratio ${id}`,
      categories: [trSlug],
      maxRatio: 0.5,
      maxSeedTime: -1,
      action: 'Stop',
      deleteSourceFiles: false,
    });

    await runJob(token, 'DownloadCleaner');

    await expect
      .poll(() => transmission.isStopped(fx.infoHash), {
        message: 'the ratio rule never stopped the Transmission torrent',
        timeout: 30_000,
      })
      .toBe(true);
  });
});
