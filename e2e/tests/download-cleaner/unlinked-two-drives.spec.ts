import { test, expect } from '@playwright/test';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import {
  getDownloadCleanerConfig,
  getUnlinkedConfig,
  listDownloadClients,
  loginAndGetToken,
  runJob,
  updateUnlinkedConfig,
} from '../helpers/app-api';
import {
  CleanerConfigSnapshot,
  DEAD_ANNOUNCE,
  clearDownloadClients,
  createCleanerQBitClient,
  deleteClient,
  enableDownloadCleaner,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { buildFolderTorrent, GeneratedTorrent } from '../helpers/torrent-fixtures';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';

const COMPOSE_FILE = resolve(__dirname, '..', '..', 'docker-compose.e2e.yml');
const DRIVE_A_DOWNLOADS = '/e2e-drive-a/downloads';
const DRIVE_A_LIBRARY = '/e2e-drive-a/library';
const DRIVE_B_DOWNLOADS = '/e2e-drive-b/downloads';
const LINKED_TORRENT = 'two-drives-linked';
const CONTROL_TORRENT = 'two-drives-control';
const CATEGORY = 'unlinked-two-drives';
const TARGET_CATEGORY = 'cleanuparr-unlinked';
const CLEANUP_FILES_SCRIPT =
  `rm -rf ${DRIVE_A_DOWNLOADS} ${DRIVE_A_LIBRARY} ${DRIVE_B_DOWNLOADS} && ` +
  `[ ! -e ${DRIVE_A_DOWNLOADS} ] && [ ! -e ${DRIVE_A_LIBRARY} ] && [ ! -e ${DRIVE_B_DOWNLOADS} ]`;

const qbit = new QBittorrentDriver();

function execInApp(script: string): string {
  const result = spawnSync(
    'docker',
    ['compose', '-f', COMPOSE_FILE, 'exec', '-T', 'app', 'sh', '-c', script],
    { encoding: 'utf8', env: process.env },
  );
  if (result.error) {
    throw result.error;
  }
  if (result.status !== 0) {
    throw new Error(`docker compose exec failed (${result.status}): ${result.stderr || result.stdout}`);
  }
  return result.stdout ?? '';
}

function fileIdentity(path: string): { device: string; inode: string } {
  const output = execInApp(`stat -c '%d %i' ${path}`).trim();
  const [device, inode] = output.split(/\s+/);
  if (!device || !inode) {
    throw new Error(`unexpected stat output for ${path}: ${output}`);
  }
  return { device, inode };
}

function buildTorrents(): { linked: GeneratedTorrent; control: GeneratedTorrent } {
  const metainfoDir = mkdtempSync(join(tmpdir(), 'cleanuparr-e2e-two-drives-'));
  try {
    return {
      linked: buildFolderTorrent(metainfoDir, LINKED_TORRENT, 32_768, DEAD_ANNOUNCE),
      control: buildFolderTorrent(metainfoDir, CONTROL_TORRENT, 32_768, DEAD_ANNOUNCE),
    };
  } finally {
    rmSync(metainfoDir, { recursive: true, force: true });
  }
}

test.describe.serial('Unlinked downloads across drives', () => {
  let token: string;

  test.beforeAll(async () => {
    token = await loginAndGetToken();
  });

  test('keeps a hardlinked torrent when another drive shares its inode number', async ({}, testInfo) => {
    test.setTimeout(180_000);

    let clientId: string | undefined;
    let previousCleaner: CleanerConfigSnapshot | undefined;
    const hashes: string[] = [];

    try {
      await clearDownloadClients(token);
      previousCleaner = await enableDownloadCleaner(token);
      await qbit.ready();
      await qbit.clearAllTorrents();
      execInApp(CLEANUP_FILES_SCRIPT);

      execInApp(
        [
          'set -e',
          'umask 000',
          `mkdir -p ${DRIVE_A_DOWNLOADS}/${LINKED_TORRENT} ${DRIVE_A_LIBRARY} ${DRIVE_A_DOWNLOADS}/${CONTROL_TORRENT} ${DRIVE_B_DOWNLOADS}`,
          `head -c 32768 /dev/zero > ${DRIVE_A_DOWNLOADS}/${LINKED_TORRENT}/data.bin`,
          `ln ${DRIVE_A_DOWNLOADS}/${LINKED_TORRENT}/data.bin ${DRIVE_A_LIBRARY}/${LINKED_TORRENT}.bin`,
          `head -c 32768 /dev/zero > ${DRIVE_A_DOWNLOADS}/${CONTROL_TORRENT}/data.bin`,
        ].join('\n'),
      );

      const downloadPath = `${DRIVE_A_DOWNLOADS}/${LINKED_TORRENT}/data.bin`;
      const downloadIdentity = fileIdentity(downloadPath);

      let collidingPath: string | undefined;
      let collidingIdentity: { device: string; inode: string } | undefined;
      for (let index = 0; index < 500; index++) {
        const candidate = `${DRIVE_B_DOWNLOADS}/filler-${index}.bin`;
        execInApp(`umask 000; : > ${candidate}`);
        const identity = fileIdentity(candidate);
        if (identity.inode === downloadIdentity.inode) {
          collidingPath = candidate;
          collidingIdentity = identity;
          break;
        }
      }

      expect(collidingPath, 'no file on the second drive shared the download inode').toBeDefined();
      expect(collidingIdentity!.inode, 'drive B file inode').toBe(downloadIdentity.inode);
      expect(collidingIdentity!.device, 'drive B file device').not.toBe(downloadIdentity.device);

      clientId = await createCleanerQBitClient(token, qbit, 'qBittorrent unlinked two drives e2e');

      const { linked, control } = buildTorrents();
      for (const torrent of [linked, control]) {
        await qbit.addSeedingTorrent({
          metainfo: torrent.metainfo,
          savePath: DRIVE_A_DOWNLOADS,
          category: CATEGORY,
          infoHash: torrent.infoHash,
        });
        hashes.push(torrent.infoHash);
        await expect
          .poll(() => qbit.getState(torrent.infoHash), {
            message: `${torrent.name} never started seeding`,
            timeout: 30_000,
            intervals: [500],
          })
          .toMatch(/^(uploading|stalledUP|forcedUP)$/);
      }

      const unlinkedRes = await updateUnlinkedConfig(token, clientId, {
        enabled: true,
        targetCategory: TARGET_CATEGORY,
        useTag: false,
        recheckHardLinksBeforeCleanup: false,
        ignoredRootDirs: [DRIVE_A_DOWNLOADS, DRIVE_B_DOWNLOADS],
        categories: [CATEGORY],
      });
      expect(unlinkedRes.ok, `updateUnlinkedConfig: ${unlinkedRes.status}`).toBe(true);

      await runJob(token, 'DownloadCleaner');

      expect(
        await qbit.getTorrentCategory(linked.infoHash),
        'the torrent with a hard link outside the ignored root lost its hardlink',
      ).toBe(CATEGORY);
      expect(
        await qbit.getTorrentCategory(control.infoHash),
        'the unlinked control torrent was not moved',
      ).toBe(TARGET_CATEGORY);
    } finally {
      const steps: Array<() => Promise<unknown>> = hashes.map((hash) => async () => {
        await qbit.deleteTorrent(hash);
        const remaining = await qbit.listTorrents();
        expect(
          remaining.some((torrent) => torrent.hash.toLowerCase() === hash.toLowerCase()),
          `torrent ${hash} was not deleted`,
        ).toBe(false);
      });
      steps.push(
        async () => {
          execInApp(CLEANUP_FILES_SCRIPT);
        },
        async () => {
          await deleteClient(token, clientId);
          if (clientId) {
            const clients = await listDownloadClients(token);
            expect(
              clients.some((client) => client.id === clientId),
              'download client was not deleted',
            ).toBe(false);
            const configRes = await getUnlinkedConfig(token, clientId);
            expect(configRes.status, 'unlinked config survived client deletion').toBe(404);
          }
        },
        async () => {
          if (!previousCleaner) {
            return;
          }
          await restoreDownloadCleaner(token, previousCleaner);
          const restored = (await (await getDownloadCleanerConfig(token)).json()) as CleanerConfigSnapshot;
          expect(restored.enabled, 'download cleaner enabled was not restored').toBe(previousCleaner.enabled);
          expect(restored.cronExpression, 'download cleaner cron was not restored').toBe(previousCleaner.cronExpression);
          expect(restored.useAdvancedScheduling, 'download cleaner advanced scheduling was not restored').toBe(
            previousCleaner.useAdvancedScheduling,
          );
          expect(restored.ignoredDownloads, 'download cleaner ignored downloads were not restored').toEqual(
            previousCleaner.ignoredDownloads,
          );
        },
      );
      await runCleanup(testInfo, steps);
    }
  });
});
