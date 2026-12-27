import { test, expect } from '@playwright/test';
import { existsSync, readdirSync } from 'node:fs';
import { join, resolve } from 'node:path';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  updateDownloadCleanerConfig,
  getDownloadCleanerConfig,
  updateOrphanedFilesConfig,
  runJob,
} from '../helpers/app-api';
import { DownloadClientStubs } from '../helpers/mocks';
import { WireMockClient } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';
import { resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared, writeFileShared } from '../helpers/shared-volume';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';

/**
 * Regression guard for the orphaned-files cleanup safety bail.
 *
 * The cleaner moves and purges nothing for a download client whose torrent
 * list it could not retrieve. Drop that guard and an erroring client makes
 * every scan-directory entry look unclaimed, so the cleaner moves real
 * downloads out.
 *
 * One client refuses the connection, so the job drops it at login.
 * The other logs in and then fails to list its torrents.
 *
 * A reachable client reporting 0 torrents is the opposite case: it claims
 * nothing, so the cleaner does scan its directories. See
 * `orphaned-files-empty-client.spec.ts`.
 */

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const APP_DOWNLOADS = '/e2e-downloads';
const SLUG = 'qbittorrent-unreachable';
const HOST_SCAN_DIR = join(HOST_DOWNLOADS, SLUG);
const HOST_ORPHANED_DIR = join(HOST_DOWNLOADS, SLUG, 'orphaned');
const APP_SCAN_DIR = `${APP_DOWNLOADS}/${SLUG}`;
const APP_ORPHANED_DIR = `${APP_DOWNLOADS}/${SLUG}/orphaned`;

const CONTROL_SLUG = 'qbittorrent-unreachable-control';
const HOST_CONTROL_SCAN_DIR = join(HOST_DOWNLOADS, CONTROL_SLUG);
const HOST_CONTROL_ORPHANED_DIR = join(HOST_CONTROL_SCAN_DIR, 'orphaned');
const APP_CONTROL_SCAN_DIR = `${APP_DOWNLOADS}/${CONTROL_SLUG}`;
const APP_CONTROL_ORPHANED_DIR = `${APP_CONTROL_SCAN_DIR}/orphaned`;

const healthy = new QBittorrentDriver();
const brokenClient = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);

function writeFile(dir: string, name: string, content = 'real-download'): string {
  mkdirShared(dir);
  const path = join(dir, name);
  writeFileShared(path, content);
  return path;
}

test.describe.serial('Orphaned files cleanup — refuses to scan when client data is untrusted', () => {
  let token: string;

  test.beforeAll(async () => {
    token = await loginAndGetToken();

    const existing = await listDownloadClients(token);
    for (const client of existing) {
      await deleteDownloadClient(token, client.id);
    }

    const dcCurrent = await (await getDownloadCleanerConfig(token)).json();
    await updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: dcCurrent.cronExpression || '0 0 * * * ?',
      useAdvancedScheduling: dcCurrent.useAdvancedScheduling ?? false,
      ignoredDownloads: [],
    });

    mkdirShared(HOST_DOWNLOADS);
    await healthy.ready();
    await healthy.clearAllTorrents();
  });

  test.beforeEach(async () => {
    // A fresh scan dir holding one fake real download.
    // A scan that runs anyway lands it in HOST_ORPHANED_DIR.
    resetDirectory(HOST_SCAN_DIR);
    mkdirShared(HOST_ORPHANED_DIR);
    resetDirectory(HOST_CONTROL_SCAN_DIR);
    mkdirShared(HOST_CONTROL_ORPHANED_DIR);

    // Each test registers its own client; remove anything stale.
    const existing = await listDownloadClients(token);
    for (const client of existing) {
      await deleteDownloadClient(token, client.id);
    }
  });

  test.afterEach(async () => {
    await brokenClient.resetAll();
  });

  test('Unreachable download client → files in the scan dir are not moved', async () => {
    // Nothing listens on port 1, so the qBit client fails to connect.
    await expectFilesLeftAlone('http://127.0.0.1:1');
  });

  test('Failing torrent list after a good login → files in the scan dir are not moved', async () => {
    await brokenClient.stubMany([
      DownloadClientStubs.qbitLoginOkStub(),
      DownloadClientStubs.qbitVersionStub(),
      {
        request: { method: 'GET', urlPath: '/api/v2/torrents/info' },
        response: { status: 500, body: 'broken' },
      },
    ]);

    await expectFilesLeftAlone(TEST_CONFIG.mocks.downloadClientUrl);

    const lists = await brokenClient.findRequests({ method: 'GET', urlPath: '/api/v2/torrents/info' });
    expect(lists.length, 'the job never asked for the torrent list').toBeGreaterThan(0);
  });

  async function expectFilesLeftAlone(host: string): Promise<void> {
    test.setTimeout(90_000);

    const realDownload = writeFile(HOST_SCAN_DIR, 'real-download.mkv');

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent unreachable',
      typeName: 'qBittorrent',
      host,
      username: 'admin',
      password: 'adminadmin',
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: APP_SCAN_DIR,
    });
    expect(createRes.ok, `createDownloadClient: ${createRes.status}`).toBe(true);
    const created = await createRes.json();

    const ofcRes = await updateOrphanedFilesConfig(token, created.id, {
      enabled: true,
      scanDirectories: [APP_SCAN_DIR],
      orphanedDirectory: APP_ORPHANED_DIR,
      minFileAgeHours: 0,
    });
    expect(ofcRes.ok, `updateOrphanedFilesConfig: ${ofcRes.status}`).toBe(true);

    // A healthy client with an empty torrent list still scans: it moves its own orphan.
    const controlOrphan = writeFile(HOST_CONTROL_SCAN_DIR, 'control-orphan.mkv', 'orphan');
    const controlRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent unreachable control',
      typeName: healthy.typeName,
      host: healthy.cleanuparrHost,
      username: healthy.username ?? '',
      password: healthy.password ?? '',
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: APP_CONTROL_SCAN_DIR,
    });
    expect(controlRes.ok, `createControlDownloadClient: ${controlRes.status}`).toBe(true);
    const control = await controlRes.json();
    try {
      const controlOfc = await updateOrphanedFilesConfig(token, control.id, {
        enabled: true,
        scanDirectories: [APP_CONTROL_SCAN_DIR],
        orphanedDirectory: APP_CONTROL_ORPHANED_DIR,
        minFileAgeHours: 0,
      });
      expect(controlOfc.ok, `control updateOrphanedFilesConfig: ${controlOfc.status}`).toBe(true);

      await runJob(token, 'DownloadCleaner');
      expect(
        existsSync(join(HOST_CONTROL_ORPHANED_DIR, 'control-orphan.mkv')),
        'the healthy control client never moved its orphan',
      ).toBe(true);
      expect(existsSync(controlOrphan)).toBe(false);
    } finally {
      await deleteDownloadClient(token, control.id);
    }

    expect(existsSync(realDownload)).toBe(true);
    expect(existsSync(join(HOST_ORPHANED_DIR, 'real-download.mkv'))).toBe(false);
    expect(readdirSync(HOST_ORPHANED_DIR)).toHaveLength(0);
  }
});
