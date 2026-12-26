import { randomBytes } from 'node:crypto';
import { test, expect } from '@playwright/test';
import {
  loginAndGetToken,
  createDownloadClient,
  deleteDownloadClient,
  listDownloadClients,
  getDownloadCleanerConfig,
  runJob,
  updateDeadTorrentConfig,
  updateDownloadCleanerConfig,
} from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';
import { countEvents } from '../helpers/download-cleaner';
import { WireMockClient, type Mapping } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';

const CATEGORY = 'dead-unregistered';
const TARGET = 'cleanuparr-dead';

function torrent(hash: string, name: string, addedOn: number): Record<string, unknown> {
  return {
    hash,
    name,
    size: 32_768,
    progress: 1,
    dlspeed: 0,
    upspeed: 0,
    ratio: 0,
    state: 'uploading',
    category: CATEGORY,
    tags: '',
    save_path: '/downloads',
    added_on: addedOn,
    seeding_time: 7200,
    downloaded: 32_768,
    num_complete: 5,
  };
}

function qbitStub(hash: string): Mapping[] {
  const query = { queryParameters: { hash: { equalTo: hash } } };

  return [
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/api/v2/torrents/properties', ...query },
      response: {
        status: 200,
        jsonBody: { save_path: '/downloads', total_size: 32_768, is_private: false },
      },
    },
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/api/v2/torrents/trackers', ...query },
      response: {
        status: 200,
        jsonBody: [
          {
            url: 'http://tracker.example/announce',
            status: 4,
            num_peers: 0,
            num_seeds: 5,
            msg: 'unregistered torrent',
          },
        ],
      },
    },
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/api/v2/torrents/files', ...query },
      response: {
        status: 200,
        jsonBody: [{ name: 'data.bin', size: 32_768, progress: 1, priority: 1, index: 0 }],
      },
    },
  ];
}

test.describe.serial('Dead torrent unregistered tracker strike', () => {
  const dlc = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);
  let token: string;
  let api: CleanuparrApi;
  let originalCleaner: Record<string, unknown>;
  let clientId: string | undefined;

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
    if (clientId) {
      await deleteDownloadClient(token, clientId).catch(() => undefined);
      clientId = undefined;
    }
    await dlc.resetAll().catch(() => undefined);
  });

  test.afterAll(async () => {
    await updateDownloadCleanerConfig(token, originalCleaner).catch(() => undefined);
  });

  test('strikes an unregistered torrent with seeders and spares one inside the grace period', async () => {
    test.setTimeout(120_000);

    const oldHash = randomBytes(20).toString('hex');
    const newHash = randomBytes(20).toString('hex');
    const now = Math.floor(Date.now() / 1000);
    const oldAddedAt = now - 7200;
    const newAddedAt = now - 60;

    await dlc.stubMany([
      {
        priority: 1,
        request: { method: 'GET', urlPath: '/api/v2/torrents/info' },
        response: {
          status: 200,
          jsonBody: [
            torrent(oldHash, 'old-unregistered', oldAddedAt),
            torrent(newHash, 'new-unregistered', newAddedAt),
          ],
        },
      },
      ...qbitStub(oldHash),
      ...qbitStub(newHash),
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
      name: 'qBittorrent unregistered tracker e2e',
      typeName: 'qBittorrent',
      host: TEST_CONFIG.mocks.downloadClientUrl,
    });
    expect(createRes.status, `createDownloadClient: ${createRes.status}`).toBeLessThan(300);
    const id = (await createRes.json()).id as string;
    clientId = id;

    const config = await updateDeadTorrentConfig(token, id, {
      enabled: true,
      targetCategory: TARGET,
      useTag: false,
      ignoreSeeders: false,
      maxStrikes: 3,
      categories: [CATEGORY],
    });
    expect(config.status, `updateDeadTorrentConfig: ${config.status}`).toBe(200);

    const oldBaseline = await countEvents(api, 'DeadTorrentStrike', oldHash);
    const newBaseline = await countEvents(api, 'DeadTorrentStrike', newHash);

    await runJob(token, 'DownloadCleaner');

    expect(await countEvents(api, 'DeadTorrentStrike', oldHash), 'the unregistered old torrent was not struck').toBe(
      oldBaseline + 1,
    );
    expect(
      await countEvents(api, 'DeadTorrentStrike', newHash),
      'the newly added unregistered torrent was struck inside the grace period',
    ).toBe(newBaseline);
  });
});
