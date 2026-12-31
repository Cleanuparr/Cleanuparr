import { test, expect } from '@playwright/test';
import { loginAndGetToken, createDownloadClient, runJob } from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';
import {
  CleanerConfigSnapshot,
  addSeedingRule,
  clearDownloadClients,
  deleteClient,
  deleteRule,
  enableDownloadCleaner,
  eventsFor,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { WireMockClient, type Mapping } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';

function cleanTorrent(hash: string, name: string, category: string, ratio: number, seedingTime: number): Record<string, unknown> {
  return {
    hash,
    name,
    size: 1000,
    progress: 1,
    dlspeed: 0,
    upspeed: 0,
    ratio,
    state: 'uploading',
    category,
    tags: '',
    save_path: '/downloads',
    seeding_time: seedingTime,
    downloaded: 1000,
    num_complete: 0,
  };
}

test.describe.serial('Download Cleaner clean reasons', () => {
  const dlc = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);
  let token: string;
  let api: CleanuparrApi;
  let previousCleaner: CleanerConfigSnapshot | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    api = new CleanuparrApi({ token });
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await dlc.waitReady();
    await dlc.resetAll();
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => dlc.resetAll(),
      () => restoreDownloadCleaner(token, previousCleaner),
    ]);
  });

  test('cleaned downloads show MaxRatioReached and MaxSeedTimeReached as their reason', async ({}, testInfo) => {
    test.setTimeout(180_000);
    const ratioHash = 'd1'.repeat(20);
    const timeHash = 'd2'.repeat(20);
    let clientId: string | undefined;
    const ruleIds: string[] = [];

    try {
      const mappings: Mapping[] = [
        {
          priority: 1,
          request: { method: 'GET', urlPath: '/api/v2/torrents/info' },
          response: {
            status: 200,
            jsonBody: [
              cleanTorrent(ratioHash, 'clean-ratio-torrent', 'clean-ratio', 2.0, 100),
              cleanTorrent(timeHash, 'clean-time-torrent', 'clean-time', 0, 7200),
            ],
          },
        },
        {
          priority: 1,
          request: { method: 'GET', urlPath: '/api/v2/torrents/properties' },
          response: { status: 200, jsonBody: { save_path: '/downloads', total_size: 1000, is_private: false } },
        },
        {
          priority: 1,
          request: { method: 'GET', urlPath: '/api/v2/torrents/trackers' },
          response: { status: 200, jsonBody: [] },
        },
        {
          priority: 1,
          request: { method: 'POST', urlPath: '/api/v2/torrents/delete' },
          response: { status: 200, body: '' },
        },
      ];
      await dlc.stubMany(mappings);

      const clientRes = await createDownloadClient(token, {
        enabled: true,
        name: `qBittorrent clean reason e2e ${Date.now()}`,
        typeName: 'qBittorrent',
        host: TEST_CONFIG.mocks.downloadClientUrl,
      });
      expect(clientRes.status, `createDownloadClient: ${clientRes.status}`).toBeLessThan(300);
      clientId = (await clientRes.json()).id as string;

      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'clean ratio reason rule',
        categories: ['clean-ratio'],
        maxRatio: 1.5,
        maxSeedTime: -1,
        deleteSourceFiles: false,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'clean time reason rule',
        categories: ['clean-time'],
        maxRatio: -1,
        maxSeedTime: 1,
        deleteSourceFiles: false,
      }));

      await runJob(token, 'DownloadCleaner');

      await expect.poll(
        async () => (await eventsFor(api, 'DownloadCleaned', ratioHash))[0]?.cleanReason,
        { message: 'expected a DownloadCleaned event with MaxRatioReached', timeout: 30_000, intervals: [500] },
      ).toBe('MaxRatioReached');
      await expect.poll(
        async () => (await eventsFor(api, 'DownloadCleaned', timeHash))[0]?.cleanReason,
        { message: 'expected a DownloadCleaned event with MaxSeedTimeReached', timeout: 30_000, intervals: [500] },
      ).toBe('MaxSeedTimeReached');
    } finally {
      await runCleanup(testInfo, [
        ...ruleIds.map((id) => async () => {
          await deleteRule(token, id);
        }),
        () => deleteClient(token, clientId),
        () => dlc.resetAll(),
      ]);
    }
  });
});
