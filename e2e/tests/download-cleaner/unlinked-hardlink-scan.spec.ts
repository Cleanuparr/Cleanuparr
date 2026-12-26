import { test, expect } from '@playwright/test';
import { join } from 'node:path';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  updateDownloadCleanerConfig,
  getDownloadCleanerConfig,
  updateUnlinkedConfig,
  runJob,
} from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';
import { eventsFor } from '../helpers/download-cleaner';
import { WireMockClient, type Mapping } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';
import { mkdirShared, writeFileShared } from '../helpers/shared-volume';
import { resetDirectory } from '../helpers/torrent-fixtures';

const HOST_DOWNLOADS = join(__dirname, '..', '..', 'test-data', 'downloads');
const SLUG = 'unlinked-hardlink-scan';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const APP_SLUG = `/e2e-downloads/qbittorrent/${SLUG}`;
const TARGET = 'cleanuparr-unlinked-scan';
const SKIP_CATEGORY = 'scan-skip-priority';
const ABORT_CATEGORY = 'scan-missing-file';

function info(hash: string, category: string): Record<string, unknown> {
  return {
    hash,
    name: `torrent-${hash.slice(0, 6)}`,
    size: 1024,
    progress: 1,
    dlspeed: 0,
    upspeed: 0,
    ratio: 0,
    state: 'uploading',
    category,
    tags: '',
    save_path: '/downloads',
    added_on: Math.floor(Date.now() / 1000) - 3600,
    seeding_time: 3600,
    downloaded: 1024,
    num_complete: 0,
  };
}

function filesStub(hash: string, files: Array<{ name: string; priority: number; index: number }>): Mapping {
  return {
    priority: 1,
    request: {
      method: 'GET',
      urlPath: '/api/v2/torrents/files',
      queryParameters: { hash: { equalTo: hash } },
    },
    response: {
      status: 200,
      jsonBody: files.map((file) => ({ size: 1024, progress: 1, ...file })),
    },
  };
}

test.describe.serial('Unlinked hardlink scan handles skip priority and missing files', () => {
  const dlc = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);
  let token: string;
  let api: CleanuparrApi;
  let originalCleaner: Record<string, unknown>;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    api = new CleanuparrApi({ token });
    originalCleaner = await (await getDownloadCleanerConfig(token)).json();
    await updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: '0 0 0 1 1 ?',
      useAdvancedScheduling: true,
      ignoredDownloads: [],
    });
    await dlc.waitReady();
    await dlc.resetAll();
    for (const client of await listDownloadClients(token)) {
      await deleteDownloadClient(token, client.id);
    }
  });

  test.afterEach(async () => {
    for (const client of await listDownloadClients(token)) {
      await deleteDownloadClient(token, client.id).catch(() => undefined);
    }
    await dlc.resetAll().catch(() => undefined);
  });

  test.afterAll(async () => {
    await updateDownloadCleanerConfig(token, originalCleaner).catch(() => undefined);
  });

  test('ignores skipped unselected files, skips a missing wanted file and moves its control', async () => {
    test.setTimeout(120_000);

    resetDirectory(HOST_SLUG);
    mkdirShared(HOST_SLUG);
    writeFileShared(join(HOST_SLUG, 'keep.bin'), 'keep');
    writeFileShared(join(HOST_SLUG, 'control.bin'), 'control');

    const skipHash = 'a'.repeat(40);
    const missingHash = 'b'.repeat(40);
    const controlHash = 'c'.repeat(40);

    await dlc.stubMany([
      {
        priority: 1,
        request: { method: 'GET', urlPath: '/api/v2/torrents/info' },
        response: {
          status: 200,
          jsonBody: [
            info(skipHash, SKIP_CATEGORY),
            info(missingHash, ABORT_CATEGORY),
            info(controlHash, ABORT_CATEGORY),
          ],
        },
      },
      filesStub(skipHash, [
        { name: 'keep.bin', priority: 1, index: 0 },
        { name: 'skip-missing.bin', priority: 0, index: 1 },
      ]),
      filesStub(missingHash, [{ name: 'missing.bin', priority: 1, index: 0 }]),
      filesStub(controlHash, [{ name: 'control.bin', priority: 1, index: 0 }]),
      {
        priority: 1,
        request: { method: 'GET', urlPath: '/api/v2/torrents/properties' },
        response: {
          status: 200,
          jsonBody: { save_path: '/downloads', total_size: 1024, is_private: false },
        },
      },
      {
        priority: 1,
        request: { method: 'GET', urlPath: '/api/v2/torrents/trackers' },
        response: { status: 200, jsonBody: [] },
      },
      {
        priority: 1,
        request: { method: 'GET', urlPath: '/api/v2/torrents/categories' },
        response: { status: 200, jsonBody: {} },
      },
      {
        priority: 1,
        request: { method: 'POST', urlPath: '/api/v2/torrents/createCategory' },
        response: { status: 200, body: '' },
      },
      {
        priority: 1,
        request: { method: 'POST', urlPath: '/api/v2/torrents/setCategory' },
        response: { status: 200, body: '' },
      },
    ]);

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent unlinked hardlink scan e2e',
      typeName: 'qBittorrent',
      host: TEST_CONFIG.mocks.downloadClientUrl,
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: APP_SLUG,
    });
    expect(createRes.status, `createDownloadClient: ${createRes.status}`).toBeLessThan(300);
    const clientId = (await createRes.json()).id;

    const unlinked = await updateUnlinkedConfig(token, clientId, {
      enabled: true,
      targetCategory: TARGET,
      useTag: false,
      recheckHardLinksBeforeCleanup: false,
      ignoredRootDirs: [],
      categories: [SKIP_CATEGORY, ABORT_CATEGORY],
    });
    expect(unlinked.ok, `updateUnlinkedConfig: ${unlinked.status}`).toBe(true);

    await runJob(token, 'DownloadCleaner');

    const categoryChanged = async (hash: string) =>
      (await eventsFor(api, 'CategoryChanged', hash)).filter((event) => event.newCategory === TARGET).length;

    expect(await categoryChanged(skipHash), 'the torrent with an unselected missing file was not moved').toBeGreaterThanOrEqual(1);
    expect(await categoryChanged(missingHash), 'the torrent with a missing wanted file was moved').toBe(0);
    expect(await categoryChanged(controlHash), 'the healthy control torrent was not moved').toBeGreaterThanOrEqual(1);
  });
});
