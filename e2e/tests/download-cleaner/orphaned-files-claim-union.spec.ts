import { existsSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, TEST_CONFIG } from '../fixtures/base';
import { runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import {
  CleanerConfigSnapshot,
  DEAD_ANNOUNCE,
  HOST_DOWNLOADS,
  clearDownloadClients,
  deleteClient,
  enableDownloadCleaner,
  restoreDownloadCleaner,
} from '../helpers/download-cleaner';
import { buildFolderTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared, writeFileShared } from '../helpers/shared-volume';
import { agePoolEntry, ORPHAN_FILES_VOLUME, takeAgedDirectory, takeAgedFile } from '../helpers/orphan-pool';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { TransmissionDriver } from '../helpers/torrent-clients/transmission';
import { adminTokens } from '../helpers/test-lifecycle';

const qbit = new QBittorrentDriver();
const transmission = new TransmissionDriver();

test.describe.serial('Orphaned files cleanup unions claims across scan-enabled clients', () => {
  let previousCleaner: CleanerConfigSnapshot | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    const token = adminTokens().accessToken;
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await qbit.ready();
    await transmission.ready();
    await qbit.clearAllTorrents();
    await transmission.clearAllTorrents();
    mkdirShared(HOST_DOWNLOADS);
  });

  test.afterEach(async () => {
    await qbit.clearAllTorrents().catch(() => undefined);
    await transmission.clearAllTorrents().catch(() => undefined);
  });

  test.afterAll(async () => {
    const token = adminTokens().accessToken;
    await qbit.clearAllTorrents().catch(() => undefined);
    await transmission.clearAllTorrents().catch(() => undefined);
    await restoreDownloadCleaner(token, previousCleaner);
  });

  test('a scan-enabled qBittorrent claim protects a torrent inside the Transmission scan dir', async ({ api }) => {
    test.setTimeout(120_000);
    const token = adminTokens().accessToken;
    const id = Date.now().toString(36);
    const qbitSlug = `claim-union-qbit-${id}`;
    const trSlug = `claim-union-tr-${id}`;
    const trHostDir = join(HOST_DOWNLOADS, 'transmission', trSlug);
    const trAppScan = `/e2e-downloads/transmission/${trSlug}`;
    const qbitAppScan = `/e2e-downloads/qbittorrent/${qbitSlug}`;
    const qbitOrphaned = `/e2e-downloads/qbittorrent/${qbitSlug}-orphaned`;
    const trOrphaned = `/e2e-downloads/transmission/${trSlug}-orphaned`;
    let qbitClientId: string | undefined;
    let trClientId: string | undefined;

    try {
      resetDirectory(join(HOST_DOWNLOADS, 'qbittorrent', qbitSlug));
      resetDirectory(join(HOST_DOWNLOADS, 'qbittorrent', `${qbitSlug}-orphaned`));
      resetDirectory(join(HOST_DOWNLOADS, 'transmission', trSlug));
      resetDirectory(join(HOST_DOWNLOADS, 'transmission', `${trSlug}-orphaned`));
      mkdirShared(join(HOST_DOWNLOADS, 'orphan-stub-src'));

      const qbitPayload = buildDownloadClientPayload('qbittorrent', {
        name: `claim union qbit ${id}`,
        host: qbit.cleanuparrHost,
        username: qbit.username ?? '',
        password: qbit.password ?? '',
        downloadDirectorySource: '/downloads',
        downloadDirectoryTarget: '/e2e-downloads/qbittorrent',
      });
      const qbitCreate = await api.downloadClient.create(qbitPayload);
      expect(qbitCreate.status, `create qbit client: ${qbitCreate.status}`).toBeLessThan(300);
      const qbitId = (await qbitCreate.json()).id as string;
      qbitClientId = qbitId;

      const trPayload = buildDownloadClientPayload('transmission', {
        name: `claim union transmission ${id}`,
        host: transmission.cleanuparrHost,
        username: transmission.username,
        password: transmission.password,
        downloadDirectorySource: '/downloads',
        downloadDirectoryTarget: '/e2e-downloads/transmission',
      });
      const trCreate = await api.downloadClient.create(trPayload);
      expect(trCreate.status, `create transmission client: ${trCreate.status}`).toBeLessThan(300);
      const trId = (await trCreate.json()).id as string;
      trClientId = trId;

      const orphanedUpdate = async (clientId: string, scan: string, orphaned: string) => {
        const res = await fetch(
          `${TEST_CONFIG.appUrl}/api/orphaned-files-config/${clientId}`,
          {
            method: 'PUT',
            headers: {
              'Content-Type': 'application/json',
              Authorization: `Bearer ${token}`,
            },
            body: JSON.stringify({
              enabled: true,
              scanDirectories: [scan],
              orphanedDirectory: orphaned,
              excludePatterns: [],
              minFileAgeHours: 0,
              purgeAfterHours: null,
            }),
          },
        );
        expect(res.ok, `updateOrphanedFilesConfig: ${res.status} ${await res.text()}`).toBe(true);
      };
      await orphanedUpdate(qbitId, qbitAppScan, qbitOrphaned);
      await orphanedUpdate(trId, trAppScan, trOrphaned);

      // The qBittorrent mapping now points at the Transmission scan dir, so its claim lands there.
      const updateQbit = await api.downloadClient.update(qbitId, {
        ...qbitPayload,
        downloadDirectoryTarget: trAppScan,
      });
      expect(updateQbit.ok, `update qbit mapping: ${updateQbit.status}`).toBe(true);

      const fx = buildFolderTorrent(join(HOST_DOWNLOADS, 'orphan-stub-src'), `claim-union-${id}`, 32_768, DEAD_ANNOUNCE);
      await qbit.addStalledTorrent({ metainfo: fx.metainfo, savePath: `/downloads/${qbitSlug}`, category: '' });
      await expect
        .poll(async () => (await qbit.listTorrents()).some((t) => t.hash.toLowerCase() === fx.infoHash.toLowerCase()), {
          message: 'the qBittorrent torrent never registered',
          timeout: 30_000,
          intervals: [500],
        })
        .toBe(true);

      // Its claim path is trAppScan/qbitSlug; create that entry and an unclaimed orphan.
      const claimedDir = takeAgedDirectory(ORPHAN_FILES_VOLUME, join(trHostDir, qbitSlug));
      writeFileShared(join(claimedDir, 'active.bin'), 'active');
      agePoolEntry(ORPHAN_FILES_VOLUME, claimedDir);
      const controlName = `control-orphan-${id}.bin`;
      takeAgedFile(ORPHAN_FILES_VOLUME, join(trHostDir, controlName), 'orphan');

      await runJob(token, 'DownloadCleaner');

      await expect
        .poll(() => existsSync(join(HOST_DOWNLOADS, 'transmission', `${trSlug}-orphaned`, controlName)), {
          message: 'the control orphan was not moved',
          timeout: 30_000,
          intervals: [500],
        })
        .toBe(true);
      expect(existsSync(join(trHostDir, qbitSlug)), 'the qBittorrent torrent claim was not honored').toBe(true);
      expect(
        existsSync(join(HOST_DOWNLOADS, 'transmission', `${trSlug}-orphaned`, qbitSlug)),
        'the claimed entry was moved to the orphaned dir',
      ).toBe(false);
    } finally {
      if (qbitClientId) {
        await deleteClient(token, qbitClientId);
      }
      if (trClientId) {
        await deleteClient(token, trClientId);
      }
      rmSync(join(HOST_DOWNLOADS, 'qbittorrent', `${qbitSlug}-orphaned`), { recursive: true, force: true });
      rmSync(join(HOST_DOWNLOADS, 'transmission', `${trSlug}-orphaned`), { recursive: true, force: true });
    }
  });
});
