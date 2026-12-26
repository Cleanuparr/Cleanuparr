import { linkSync, rmSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { loginAndGetToken, createDownloadClient, runJob, updateUnlinkedConfig } from '../helpers/app-api';
import {
  CleanerConfigSnapshot,
  DEAD_ANNOUNCE,
  clearDownloadClients,
  deleteClient,
  enableDownloadCleaner,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { buildFolderTorrent } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { TransmissionDriver } from '../helpers/torrent-clients/transmission';
import { CleanuparrApi } from '../helpers/api';
import { test, expect } from '@playwright/test';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const qbit = new QBittorrentDriver();
const transmission = new TransmissionDriver();

async function finishedRuns(token: string): Promise<number> {
  const res = await new CleanuparrApi({ token }).stats.get({ hours: 24 });
  const body: { jobs: { byType: Record<string, { completed: number; failed: number } | undefined> } } = await res.json();
  const stats = body.jobs.byType.DownloadCleaner;
  return (stats?.completed ?? 0) + (stats?.failed ?? 0);
}

test.describe.serial('Unlinked cleanup with shared ignored root directories', () => {
  let token: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  let qbitClientId: string | undefined;
  let transmissionClientId: string | undefined;
  const cleanupDirs: string[] = [];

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
      ...cleanupDirs.splice(0).map((dir) => async () => rmSync(dir, { recursive: true, force: true })),
      () => deleteClient(token, qbitClientId),
      () => deleteClient(token, transmissionClientId),
    ]);
    qbitClientId = undefined;
    transmissionClientId = undefined;
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [() => restoreDownloadCleaner(token, previousCleaner)]);
  });

  test('counts a shared ignored root hardlink once across two clients', async () => {
    test.setTimeout(180_000);
    const id = Date.now().toString(36);
    const qbitSlug = `qb-shared-${id}`;
    const trSlug = `tr-shared-${id}`;
    const rootSlug = `shared-ignored-${id}`;
    const target = `cleanuparr-shared-target-${id}`;
    const qbitHostDir = join(HOST_DOWNLOADS, 'qbittorrent', qbitSlug);
    const trHostDir = join(HOST_DOWNLOADS, 'transmission', trSlug);
    const ignoredRootHost = join(HOST_DOWNLOADS, rootSlug);
    const ignoredRootApp = `/e2e-downloads/${rootSlug}`;
    cleanupDirs.push(qbitHostDir, trHostDir, ignoredRootHost);
    mkdirShared(qbitHostDir);
    mkdirShared(trHostDir);
    mkdirShared(ignoredRootHost);

    const qbitLinked = buildFolderTorrent(qbitHostDir, `qbit-linked-${id}`, 32_768, DEAD_ANNOUNCE);
    const qbitControl = buildFolderTorrent(qbitHostDir, `qbit-control-${id}`, 32_768, DEAD_ANNOUNCE);
    const trLinked = buildFolderTorrent(trHostDir, `tr-linked-${id}`, 32_768, DEAD_ANNOUNCE);
    linkSync(join(qbitLinked.contentPath, 'data.bin'), join(ignoredRootHost, 'qbit-link.bin'));
    linkSync(join(trLinked.contentPath, 'data.bin'), join(ignoredRootHost, 'transmission-link.bin'));

    const qbitCreate = await createDownloadClient(token, {
      enabled: true,
      name: `qBittorrent shared ignored root ${id}`,
      typeName: qbit.typeName,
      host: qbit.cleanuparrHost,
      username: qbit.username ?? '',
      password: qbit.password ?? '',
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: '/e2e-downloads/qbittorrent',
    });
    expect(qbitCreate.status).toBeLessThan(300);
    qbitClientId = (await qbitCreate.json()).id;

    const trCreate = await createDownloadClient(token, {
      enabled: true,
      name: `Transmission shared ignored root ${id}`,
      typeName: transmission.typeName,
      host: transmission.cleanuparrHost,
      username: transmission.username,
      password: transmission.password,
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: '/e2e-downloads/transmission',
    });
    expect(trCreate.status).toBeLessThan(300);
    transmissionClientId = (await trCreate.json()).id;

    const qbitConfig = await updateUnlinkedConfig(token, qbitClientId!, {
      enabled: true,
      targetCategory: target,
      useTag: false,
      recheckHardLinksBeforeCleanup: false,
      ignoredRootDirs: [ignoredRootApp],
      categories: [qbitSlug],
    });
    expect(qbitConfig.ok).toBe(true);
    const trConfig = await updateUnlinkedConfig(token, transmissionClientId!, {
      enabled: true,
      targetCategory: target,
      useTag: false,
      recheckHardLinksBeforeCleanup: false,
      ignoredRootDirs: [ignoredRootApp],
      categories: [trSlug],
    });
    expect(trConfig.ok).toBe(true);

    for (const fixture of [
      { fx: qbitLinked, category: qbitSlug, isControl: false },
      { fx: qbitControl, category: qbitSlug, isControl: true },
    ]) {
      await qbit.addSeedingTorrent({
        metainfo: fixture.fx.metainfo,
        savePath: `/downloads/${qbitSlug}`,
        category: fixture.category,
        infoHash: fixture.fx.infoHash,
      });
      await expect
        .poll(() => qbit.getState(fixture.fx.infoHash), { message: 'qBittorrent never seeded a torrent', timeout: 30_000 })
        .toMatch(/^(queuedUP|uploading|stalledUP|forcedUP)$/);
    }
    await transmission.addSeedingTorrent({
      metainfo: trLinked.metainfo,
      savePath: `/downloads/${trSlug}`,
      category: trSlug,
      infoHash: trLinked.infoHash,
    });
    await expect
      .poll(async () => (await transmission.getTorrentInfo(trLinked.infoHash)).status, {
        message: 'Transmission never seeded the linked torrent',
        timeout: 30_000,
      })
      .toBe(6);

    const runsBefore = await finishedRuns(token);
    await runJob(token, 'DownloadCleaner');
    await expect
      .poll(() => finishedRuns(token), { message: 'the Download Cleaner run never finished', timeout: 60_000 })
      .toBeGreaterThan(runsBefore);

    await expect
      .poll(() => qbit.getTorrentCategory(qbitControl.infoHash), {
        message: 'the unlinked control torrent was not moved',
        timeout: 30_000,
      })
      .toBe(target);
    expect(await qbit.getTorrentCategory(qbitLinked.infoHash), 'the qBittorrent hardlinked torrent was moved').toBe(
      qbitSlug,
    );
    expect(
      ((await transmission.getTorrentDownloadDir(trLinked.infoHash)) ?? '').replace(/\/$/, '').endsWith(`/${trSlug}`),
      'the Transmission hardlinked torrent was moved',
    ).toBe(true);
  });
});
