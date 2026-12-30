import { randomBytes } from 'node:crypto';
import { test, expect } from '@playwright/test';
import {
  loginAndGetToken,
  createDownloadClient,
  deleteDownloadClient,
  listDownloadClients,
  getDownloadCleanerConfig,
  runJob,
  updateDownloadCleanerConfig,
} from '../helpers/app-api';
import { DownloadClientStubs } from '../helpers/mocks';
import { WireMockClient } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';

test.describe.serial('Download Cleaner with no seeded features', () => {
  const dlc = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);
  let token: string;
  let originalCleaner: Record<string, unknown>;
  let clientId: string | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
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

  test('does not request trackers when no seeding, unlinked or dead torrent setting is enabled', async () => {
    test.setTimeout(120_000);

    const hash = randomBytes(20).toString('hex');
    await dlc.stubMany([
      DownloadClientStubs.qbitLoginOkStub(),
      DownloadClientStubs.qbitVersionStub(),
      {
        priority: 1,
        request: { method: 'GET', urlPath: '/api/v2/torrents/info' },
        response: {
          status: 200,
          jsonBody: [
            {
              hash,
              name: 'completed-torrent',
              size: 1000,
              progress: 1,
              dlspeed: 0,
              upspeed: 0,
              ratio: 0,
              state: 'uploading',
              category: 'completed',
              tags: '',
              save_path: '/downloads',
              downloaded: 1000,
            },
          ],
        },
      },
      {
        priority: 1,
        request: { method: 'GET', urlPath: '/api/v2/torrents/trackers' },
        response: {
          status: 200,
          jsonBody: [{ url: 'http://tracker.example/announce', status: 2, num_peers: 0, num_seeds: 0, msg: '' }],
        },
      },
    ]);

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent no-feature lookup e2e',
      typeName: 'qBittorrent',
      host: TEST_CONFIG.mocks.downloadClientUrl,
      username: 'admin',
      password: 'adminadmin',
    });
    expect(createRes.status, `createDownloadClient: ${createRes.status}`).toBeLessThan(300);
    clientId = (await createRes.json()).id as string;

    await dlc.resetRequests();
    await runJob(token, 'DownloadCleaner');

    expect(
      await dlc.findRequests({ method: 'POST', urlPath: '/api/v2/auth/login' }),
      'the job never reached the client',
    ).not.toHaveLength(0);
    expect(await dlc.findRequests({ method: 'GET', urlPath: '/api/v2/torrents/trackers' })).toHaveLength(0);
  });
});
