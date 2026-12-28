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
  triggerJob,
} from '../helpers/app-api';
import { WireMockClient, DownloadClientStubs } from '../helpers/mocks';
import { TEST_CONFIG } from '../helpers/test-config';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared, writeFileShared } from '../helpers/shared-volume';
import { ORPHAN_FILES_VOLUME, takeAgedFile } from '../helpers/orphan-pool';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const SLUG = 'sab-fresh-missing-list';
const HOST_SCAN_DIR = join(HOST_DOWNLOADS, SLUG);
const HOST_ORPHANED_DIR = join(HOST_DOWNLOADS, SLUG, 'orphaned');
const APP_SCAN_DIR = `/e2e-downloads/${SLUG}`;
const APP_ORPHANED_DIR = `/e2e-downloads/${SLUG}/orphaned`;

const SIBLING_SLUG = 'sab-fresh-missing-list-qbit';
const HOST_SIBLING_SCAN_DIR = join(HOST_DOWNLOADS, SIBLING_SLUG);
const HOST_SIBLING_ORPHANED_DIR = join(HOST_DOWNLOADS, SIBLING_SLUG, 'orphaned');
const APP_SIBLING_SCAN_DIR = `/e2e-downloads/${SIBLING_SLUG}`;
const APP_SIBLING_ORPHANED_DIR = `/e2e-downloads/${SIBLING_SLUG}/orphaned`;

async function triggerAndWaitForSentinel(token: string): Promise<void> {
  const sentinel = `sentinel-${Date.now().toString(36)}.mkv`;
  takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_SIBLING_SCAN_DIR, sentinel), 'orphan');

  const res = await triggerJob(token, 'DownloadCleaner');
  expect(res.ok, `triggerJob: ${res.status}`).toBe(true);

  await expect
    .poll(() => existsSync(join(HOST_SIBLING_ORPHANED_DIR, sentinel)), { timeout: 30_000 })
    .toBe(true);
}

async function triggerAndSettle(token: string): Promise<void> {
  await triggerAndWaitForSentinel(token);
  await triggerAndWaitForSentinel(token);
}

test.describe.serial('Orphaned files cleanup: fresh entries and replies without lists', () => {
  const downloadClientMock = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);
  let token: string;
  let clientId: string;
  let siblingId: string;

  test.beforeAll(async () => {
    test.setTimeout(90_000);
    token = await loginAndGetToken();
    await downloadClientMock.waitReady();

    for (const client of await listDownloadClients(token)) {
      await deleteDownloadClient(token, client.id);
    }

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'SABnzbd fresh and missing-list e2e',
      type: 'Usenet',
      typeName: 'Sabnzbd',
      host: TEST_CONFIG.mocks.downloadClientUrl,
      apiKey: 'e2e-key',
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: APP_SCAN_DIR,
    });
    expect(createRes.status, `createDownloadClient: ${createRes.status}`).toBeLessThan(300);
    clientId = (await createRes.json()).id;

    const dcCurrent = await (await getDownloadCleanerConfig(token)).json();
    await updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: dcCurrent.cronExpression || '0 0 * * * ?',
      useAdvancedScheduling: dcCurrent.useAdvancedScheduling ?? false,
      ignoredDownloads: [],
    });

    const ofc = await updateOrphanedFilesConfig(token, clientId, {
      enabled: true,
      scanDirectories: [APP_SCAN_DIR],
      orphanedDirectory: APP_ORPHANED_DIR,
      excludePatterns: [],
      minFileAgeHours: 0,
      purgeAfterHours: null,
    });
    expect(ofc.status).toBe(200);

    const qbitDriver = new QBittorrentDriver();
    await qbitDriver.ready();
    await qbitDriver.clearAllTorrents();

    const siblingRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent sibling for sab-fresh-missing-list',
      typeName: qbitDriver.typeName,
      type: 'Torrent',
      host: qbitDriver.cleanuparrHost,
      username: qbitDriver.username ?? '',
      password: qbitDriver.password ?? '',
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: APP_SIBLING_SCAN_DIR,
    });
    expect(siblingRes.status).toBeLessThan(300);
    siblingId = (await siblingRes.json()).id;

    const siblingOfc = await updateOrphanedFilesConfig(token, siblingId, {
      enabled: true,
      scanDirectories: [APP_SIBLING_SCAN_DIR],
      orphanedDirectory: APP_SIBLING_ORPHANED_DIR,
      excludePatterns: [],
      minFileAgeHours: 0,
      purgeAfterHours: null,
    });
    expect(siblingOfc.status).toBe(200);
  });

  test.afterAll(async () => {
    if (clientId) {
      await deleteDownloadClient(token, clientId).catch(() => undefined);
    }
    if (siblingId) {
      await deleteDownloadClient(token, siblingId).catch(() => undefined);
    }
  });

  test.beforeEach(async () => {
    resetDirectory(HOST_SCAN_DIR);
    mkdirShared(HOST_ORPHANED_DIR);
    resetDirectory(HOST_SIBLING_SCAN_DIR);
    mkdirShared(HOST_SIBLING_ORPHANED_DIR);
    await downloadClientMock.resetAll();
  });

  test('a fresh orphan is kept with minFileAgeHours 0 while an aged one is moved', async () => {
    test.setTimeout(120_000);
    const fresh = join(HOST_SCAN_DIR, 'fresh.mkv');
    writeFileShared(fresh, 'fresh');
    const aged = takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_SCAN_DIR, 'aged.mkv'), 'aged');

    await downloadClientMock.stub(DownloadClientStubs.sabQueueStub([]));
    await downloadClientMock.stub(DownloadClientStubs.sabHistoryStub([]));
    await downloadClientMock.stub(DownloadClientStubs.sabGetConfigStub('/downloads/incomplete'));

    await triggerAndSettle(token);

    expect(existsSync(aged)).toBe(false);
    expect(readdirSync(HOST_ORPHANED_DIR)).toContain('aged.mkv');
    expect(existsSync(fresh), 'a fresh orphan must stay with minFileAgeHours 0').toBe(true);
    expect(readdirSync(HOST_ORPHANED_DIR)).not.toContain('fresh.mkv');
  });

  test('a queue reply without slots moves nothing', async () => {
    test.setTimeout(120_000);
    const orphan = takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_SCAN_DIR, 'orphan.mkv'), 'orphan');

    await downloadClientMock.stub(DownloadClientStubs.sabQueueWithoutSlotsStub());
    await downloadClientMock.stub(DownloadClientStubs.sabHistoryStub([]));
    await downloadClientMock.stub(DownloadClientStubs.sabGetConfigStub('/downloads/incomplete'));

    await triggerAndSettle(token);

    expect(existsSync(orphan), 'a reply without slots must not read as an empty client').toBe(true);
    expect(readdirSync(HOST_ORPHANED_DIR)).toHaveLength(0);
  });

  test('a history reply without slots moves nothing', async () => {
    test.setTimeout(120_000);
    const orphan = takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_SCAN_DIR, 'orphan.mkv'), 'orphan');

    await downloadClientMock.stub(DownloadClientStubs.sabQueueStub([]));
    await downloadClientMock.stub(DownloadClientStubs.sabHistoryWithoutSlotsStub());
    await downloadClientMock.stub(DownloadClientStubs.sabGetConfigStub('/downloads/incomplete'));

    await triggerAndSettle(token);

    expect(existsSync(orphan), 'a history reply without slots must not read as an empty client').toBe(true);
    expect(readdirSync(HOST_ORPHANED_DIR)).toHaveLength(0);
  });
});
