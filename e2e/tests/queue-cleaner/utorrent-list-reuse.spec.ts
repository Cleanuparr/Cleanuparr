import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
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

function utorrentRow(hash: string, name: string): unknown[] {
  return [
    hash,
    9,
    name,
    100_000,
    500,
    50_000,
    0,
    0,
    0,
    1024,
    60,
    '',
    1,
    10,
    1,
    10,
    1,
    0,
    0,
    '',
    '',
    '',
    '',
    1_700_000_000,
    0,
    '',
    '/downloads',
  ];
}

async function stubUTorrentQueue(mocks: MockServers, hashes: string[]): Promise<void> {
  const mappings: Mapping[] = [
    {
      request: { method: 'GET', urlPath: '/gui/token.html' },
      response: {
        status: 200,
        body: `<html><div id='token'>utoken</div></html>`,
        headers: { 'Content-Type': 'text/html', 'Set-Cookie': 'GUID=guid; Path=/' },
      },
    },
    {
      request: { method: 'GET', urlPath: '/gui/', queryParameters: { list: { equalTo: '1' } } },
      response: {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          torrents: hashes.map((hash, index) => utorrentRow(hash, `utorrent-reuse-${index}`)),
          label: [],
        }),
      },
    },
  ];

  for (const hash of hashes) {
    mappings.push(
      {
        request: { method: 'GET', urlPath: '/gui/', queryParameters: { action: { equalTo: 'getfiles' }, hash: { equalTo: hash } } },
        response: {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ files: [hash, [['video.mkv', '1000', '500', '1']]] }),
        },
      },
      {
        request: { method: 'GET', urlPath: '/gui/', queryParameters: { action: { equalTo: 'getprops' }, hash: { equalTo: hash } } },
        response: {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            props: [{ hash, trackers: '', uploadlimit: -1, downloadlimit: -1, pex: 1, dht: 1, seedratio: 1000 }],
          }),
        },
      },
    );
  }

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

test.describe.serial('uTorrent list reuse across queue items', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
  });

  test('one list request covers every queue item in a run', async ({ mocks }) => {
    test.setTimeout(120_000);
    const baselineQc = await admin.queueCleaner.getJsonConfig();
    const clientName = `utorrent-reuse-${Date.now()}`;
    const hashes = [uniqueHash(), uniqueHash()];

    try {
      await setupQueueCheckEnvironment(admin, {
        clientName,
        client: buildDownloadClientPayload('utorrent', {
          name: clientName,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          username: 'admin',
          password: 'admin',
        }),
      });
      await configureQuietQueueCleaner(admin);
      const rule = await admin.queueCleaner.createRule('slow', {
        name: `utorrent-reuse-slow-${Date.now()}`,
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

      await stubUTorrentQueue(mocks, hashes);
      await stubArrQueue(mocks, [
        { id: 7901, title: 'utorrent-reuse-a', downloadId: hashes[0], seriesId: 1, episodeId: 1 },
        { id: 7902, title: 'utorrent-reuse-b', downloadId: hashes[1], seriesId: 1, episodeId: 2 },
      ]);
      await mocks.downloadClient.resetRequests();

      await runJob(token, 'QueueCleaner');

      await waitForEventCount(admin, 'SlowSpeedStrike', hashes[0], 1);
      await waitForEventCount(admin, 'SlowSpeedStrike', hashes[1], 1);

      const listRequests = (await mocks.downloadClient.findRequests({ method: 'GET', urlPath: '/gui/' }))
        .filter((request) => request.url.includes('list=1'));
      expect(listRequests, 'the torrent list must be loaded once for both queue items').toHaveLength(1);
    } finally {
      await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
      await deleteRules().catch(() => undefined);
      await cleanupQueueCheckEnvironment(admin).catch(() => undefined);
    }
  });
});
