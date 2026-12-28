import { test, expect } from '@playwright/test';
import { existsSync, readdirSync, statSync, utimesSync } from 'node:fs';
import { join, resolve } from 'node:path';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  updateDownloadCleanerConfig,
  getDownloadCleanerConfig,
  updateOrphanedFilesConfig,
  getGeneralConfig,
  updateGeneralConfig,
  triggerJob,
  createNotificationProvider,
  deleteNotificationProvider,
} from '../helpers/app-api';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { buildFolderTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared, writeFileShared } from '../helpers/shared-volume';
import { ORPHAN_FILES_VOLUME, takeAgedFile } from '../helpers/orphan-pool';
import { WireMockClient } from '../helpers/mocks/wiremock-client';
import { ntfyTopicStub } from '../helpers/mocks/notification-stubs';
import { TEST_CONFIG } from '../helpers/test-config';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const APP_DOWNLOADS = '/e2e-downloads';
const SLUG = 'qbittorrent-events';
const HOST_SCAN_DIR = join(HOST_DOWNLOADS, SLUG);
const HOST_ORPHANED_DIR = join(HOST_SCAN_DIR, 'orphaned');
const APP_SCAN_DIR = `${APP_DOWNLOADS}/${SLUG}`;
const APP_ORPHANED_DIR = `${APP_SCAN_DIR}/orphaned`;

// A decoy torrent outside the scan dir keeps the client from being empty.
const HOST_DECOY_PARENT = join(HOST_DOWNLOADS, 'qbittorrent');
const CLIENT_DECOY_PARENT = '/downloads';
const DECOY_NAME = '__cleanuparr_decoy__';

interface OrphanedEvent {
  eventType: string;
  itemTitle: string;
  isDryRun: boolean;
  orphanedSourcePath: string | null;
  orphanedDestinationPath: string | null;
}

function backdate(path: string, hoursAgo: number): void {
  const t = (Date.now() - hoursAgo * 3600_000) / 1000;
  utimesSync(path, t, t);
  if (statSync(path).isDirectory()) {
    for (const e of readdirSync(path)) {
      backdate(join(path, e), hoursAgo);
    }
  }
}

// Events outlive a retry, so each attempt needs a name no earlier attempt recorded.
function attemptName(base: string): string {
  return `${base}-${Date.now()}.bin`;
}

function writeOrphanFile(dir: string, name: string): string {
  mkdirShared(dir);
  const path = join(dir, name);
  writeFileShared(path, 'orphan');
  return path;
}

async function queryEvents(token: string, eventType: string, search: string): Promise<OrphanedEvent[]> {
  const url = `${TEST_CONFIG.appUrl}/api/events?eventType=${eventType}&search=${encodeURIComponent(search)}&pageSize=50`;
  const res = await fetch(url, { headers: { Authorization: `Bearer ${token}` } });
  if (!res.ok) {
    throw new Error(`events lookup failed: ${res.status} ${await res.text()}`);
  }
  return (await res.json()).items ?? [];
}

test.describe.serial('Orphaned files cleanup: events and notifications', () => {
  const driver = new QBittorrentDriver();
  const notify = new WireMockClient(TEST_CONFIG.mocks.notifyAdminUrl);
  let token: string;
  let clientId: string;
  let providerId: string;

  const trigger = async (): Promise<void> => {
    const res = await triggerJob(token, 'DownloadCleaner');
    expect(res.ok, `triggerJob: ${res.status}`).toBe(true);
  };

  const waitForEvents = async (eventType: string, name: string): Promise<OrphanedEvent[]> => {
    await expect
      .poll(async () => (await queryEvents(token, eventType, name)).length, {
        message: `${eventType} events for ${name}`,
        timeout: 30_000,
        intervals: [500],
      })
      .toBe(1);
    return queryEvents(token, eventType, name);
  };

  const notificationsWith = async (text: string): Promise<number> =>
    (await notify.findRequests({ method: 'POST' })).filter((r) => JSON.stringify(r).includes(text)).length;

  const configure = async (purgeAfterHours: number | null): Promise<void> => {
    const res = await updateOrphanedFilesConfig(token, clientId, {
      enabled: true,
      scanDirectories: [APP_SCAN_DIR],
      orphanedDirectory: APP_ORPHANED_DIR,
      excludePatterns: [],
      minFileAgeHours: 0,
      purgeAfterHours,
    });
    expect(res.ok, `updateOrphanedFilesConfig: ${res.status}`).toBe(true);
  };

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();
    for (const c of await listDownloadClients(token)) {
      await deleteDownloadClient(token, c.id);
    }

    const dc = await (await getDownloadCleanerConfig(token)).json();
    await updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: dc.cronExpression || '0 0 * * * ?',
      useAdvancedScheduling: dc.useAdvancedScheduling ?? false,
      ignoredDownloads: [],
    });

    mkdirShared(HOST_DOWNLOADS);
    await driver.ready();
    await driver.clearAllTorrents();

    mkdirShared(HOST_DECOY_PARENT);
    const decoy = buildFolderTorrent(HOST_DECOY_PARENT, DECOY_NAME);
    await driver.addTorrent({
      metainfo: decoy.metainfo,
      savePath: CLIENT_DECOY_PARENT,
      name: DECOY_NAME,
      infoHash: decoy.infoHash,
    });
    await expect
      .poll(async () => (await driver.listTorrents()).some((t) => t.hash.toLowerCase() === decoy.infoHash.toLowerCase()), {
        message: 'decoy torrent registered in qBittorrent',
        timeout: 15_000,
      })
      .toBe(true);

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent events',
      typeName: driver.typeName,
      host: driver.cleanuparrHost,
      username: driver.username ?? '',
      password: driver.password ?? '',
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: APP_SCAN_DIR,
    });
    expect(createRes.ok, `createDownloadClient: ${createRes.status}`).toBe(true);
    clientId = (await createRes.json()).id;

    await notify.resetAll();
    await notify.stub(ntfyTopicStub());
    const providerRes = await createNotificationProvider(token, 'ntfy', {
      name: 'ntfy-orphaned-files-e2e',
      isEnabled: true,
      onOrphanedFileMoved: true,
      onOrphanedFilePurged: true,
      serverUrl: TEST_CONFIG.mocks.notifyUrl,
      topics: ['cleanuparr-e2e-orphaned-files'],
      authenticationType: 'None',
      priority: 'Default',
    });
    expect(providerRes.status).toBe(201);
    providerId = (await providerRes.json()).id;
  });

  test.beforeEach(async () => {
    resetDirectory(HOST_SCAN_DIR);
    mkdirShared(HOST_ORPHANED_DIR);
    await notify.resetRequests();
  });

  test.afterAll(async () => {
    const current = await getGeneralConfig(token);
    await updateGeneralConfig(token, { ...current, dryRun: false }).catch(() => {});
    await driver.clearAllTorrents().catch(() => {});
    if (clientId) {
      await deleteDownloadClient(token, clientId).catch(() => {});
    }
    if (providerId) {
      await deleteNotificationProvider(token, providerId).catch(() => {});
    }
  });

  test('moving an orphan records one event and sends one notification', async () => {
    test.setTimeout(90_000);

    const name = attemptName('moved-event');
    const orphan = takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_SCAN_DIR, name), 'orphan');
    await configure(null);

    await trigger();
    const events = await waitForEvents('OrphanedFileMoved', name);

    expect(existsSync(orphan)).toBe(false);
    expect(events[0]).toMatchObject({
      itemTitle: name,
      isDryRun: false,
      orphanedSourcePath: `${APP_SCAN_DIR}/${name}`,
      orphanedDestinationPath: `${APP_ORPHANED_DIR}/${name}`,
    });
    await expect
      .poll(() => notificationsWith('Moved orphaned entry'), { timeout: 30_000, intervals: [500] })
      .toBe(1);
  });

  test('purging an aged entry records one event and sends one notification', async () => {
    test.setTimeout(90_000);

    const name = attemptName('purged-event');
    const aged = writeOrphanFile(HOST_ORPHANED_DIR, name);
    backdate(aged, 25);
    await configure(24);

    await trigger();
    const events = await waitForEvents('OrphanedFilePurged', name);

    expect(existsSync(aged)).toBe(false);
    expect(events[0]).toMatchObject({
      itemTitle: name,
      isDryRun: false,
      orphanedSourcePath: `${APP_ORPHANED_DIR}/${name}`,
    });
    await expect
      .poll(() => notificationsWith('Purged orphaned entry'), { timeout: 30_000, intervals: [500] })
      .toBe(1);
  });

  test.describe('DryRun', () => {
    test.afterEach(async () => {
      const current = await getGeneralConfig(token);
      await updateGeneralConfig(token, { ...current, dryRun: false });
    });

    test('records a dry run event without moving the file or notifying', async () => {
      test.setTimeout(90_000);

      const name = attemptName('dry-run-event');
      const orphan = takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_SCAN_DIR, name), 'orphan');
      const current = await getGeneralConfig(token);
      await updateGeneralConfig(token, { ...current, dryRun: true });
      await configure(null);

      await trigger();
      const events = await waitForEvents('OrphanedFileMoved', name);

      expect(events[0]).toMatchObject({ itemTitle: name, isDryRun: true });
      expect(existsSync(orphan)).toBe(true);
      expect(existsSync(join(HOST_ORPHANED_DIR, name))).toBe(false);

      // Delivery is asynchronous, so give a wrongly sent notification time to arrive.
      await new Promise((r) => setTimeout(r, 5_000));
      expect(await notify.findRequests({ method: 'POST' })).toHaveLength(0);
    });

    test('records a dry run purge event and keeps the aged entry', async () => {
      test.setTimeout(90_000);

      const name = attemptName('dry-run-purge-event');
      const aged = writeOrphanFile(HOST_ORPHANED_DIR, name);
      backdate(aged, 25);
      const current = await getGeneralConfig(token);
      await updateGeneralConfig(token, { ...current, dryRun: true });
      await configure(24);

      await trigger();
      const events = await waitForEvents('OrphanedFilePurged', name);

      expect(events[0]).toMatchObject({ itemTitle: name, isDryRun: true });
      expect(existsSync(aged)).toBe(true);
    });
  });
});
