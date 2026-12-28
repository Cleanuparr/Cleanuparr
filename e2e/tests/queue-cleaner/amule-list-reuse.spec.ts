import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { DownloadClientStubs } from '../helpers/mocks';
import type { Mapping, MockServers } from '../helpers/mocks';
import {
  cleanupQueueCheckEnvironment,
  configureQuietQueueCleaner,
  setupQueueCheckEnvironment,
  stubArrQueue,
  uniqueHash,
  waitForEventCount,
} from '../helpers/queue-check';
import { test, expect, TEST_CONFIG } from '../fixtures/base';

let token: string;
let admin: CleanuparrApi;

function amuleDownload(hash: string, name: string): Record<string, unknown> {
  return {
    hash,
    name,
    size_bytes: 100_000,
    completed_bytes: 50_000,
    speed_bytes_per_second: 1024,
    status: 'downloading',
    category_index: 0,
    sources: { total: 5, unavailable: 0 },
    progress: { percent: 50 },
  };
}

async function stubAmuleQueue(mocks: MockServers, hashes: string[]): Promise<void> {
  const downloads = hashes.map((hash, index) => amuleDownload(hash, `amule-reuse-${index}`));
  const mappings: Mapping[] = [
    DownloadClientStubs.amuleHealthStub(),
    DownloadClientStubs.amuleVersionStub(),
    DownloadClientStubs.amuleLoginOkStub(),
    {
      request: { method: 'GET', urlPath: '/api/v1/downloads' },
      response: { status: 200, jsonBody: { downloads, total: downloads.length } },
    },
    {
      request: { method: 'GET', urlPath: '/api/v1/categories' },
      response: {
        status: 200,
        jsonBody: { categories: [{ index: 0, name: 'normal', save_path: '/downloads' }], total: 1 },
      },
    },
  ];

  await mocks.downloadClient.stubMany(mappings);
}

async function deleteRules(): Promise<void> {
  for (const kind of ['slow', 'stall'] as const) {
    const rules = await (await admin.queueCleaner.listRules(kind)).json();
    for (const rule of rules ?? []) {
      await admin.queueCleaner.deleteRule(kind, (rule as { id: string }).id);
    }
  }
}

test.describe.serial('aMule list reuse across queue items', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
  });

  test('one list request covers every queue item in a run', async ({ mocks }) => {
    test.setTimeout(120_000);
    const baselineQc = await admin.queueCleaner.getJsonConfig();
    const clientName = `amule-reuse-${Date.now()}`;
    const hashes = [uniqueHash(), uniqueHash()];

    try {
      await setupQueueCheckEnvironment(admin, {
        clientName,
        client: buildDownloadClientPayload('amule', {
          name: clientName,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          password: 'admin',
        }),
      });
      await configureQuietQueueCleaner(admin);
      const rule = await admin.queueCleaner.createRule('slow', {
        name: `amule-reuse-slow-${Date.now()}`,
        enabled: true,
        maxStrikes: 3,
        privacyType: 'Both',
        contentType: 'All',
        minCompletionPercentage: 0,
        maxCompletionPercentage: 100,
        deletePrivateTorrentsFromClient: false,
        changeCategory: false,
        resetStrikesOnProgress: false,
        minSpeed: '100KB',
        maxTimeHours: 0,
        ignoreAboveSize: null,
        ignoreWhileAltSpeedActive: false,
      });
      expect(rule.status, await rule.text()).toBeLessThan(300);

      await stubAmuleQueue(mocks, hashes);
      await stubArrQueue(mocks, [
        { id: 7911, title: 'amule-reuse-a', downloadId: hashes[0], seriesId: 1, episodeId: 11 },
        { id: 7912, title: 'amule-reuse-b', downloadId: hashes[1], seriesId: 1, episodeId: 12 },
      ]);
      await mocks.downloadClient.resetRequests();

      await runJob(token, 'QueueCleaner');

      await waitForEventCount(admin, 'SlowSpeedStrike', hashes[0], 1);
      await waitForEventCount(admin, 'SlowSpeedStrike', hashes[1], 1);

      const listRequests = await mocks.downloadClient.findRequests({ method: 'GET', urlPath: '/api/v1/downloads' });
      expect(listRequests, 'the download list must be loaded once for both queue items').toHaveLength(1);
    } finally {
      await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
      await deleteRules().catch(() => undefined);
      await cleanupQueueCheckEnvironment(admin).catch(() => undefined);
    }
  });
});
