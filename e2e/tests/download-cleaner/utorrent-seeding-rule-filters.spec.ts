import { test, expect } from '@playwright/test';
import { loginAndGetToken, createDownloadClient, runJob } from '../helpers/app-api';
import {
  CleanerConfigSnapshot,
  addSeedingRule,
  clearDownloadClients,
  deleteClient,
  deleteRule,
  enableDownloadCleaner,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { WireMockClient, type Mapping } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';

interface FakeUTorrentTorrent {
  hash: string;
  name: string;
  category: string;
  isPrivate?: boolean;
  ratioRaw?: number;
  seeds?: number;
  trackers?: string[];
}

function row(torrent: FakeUTorrentTorrent): unknown[] {
  return [
    torrent.hash,
    9,
    torrent.name,
    100_000,
    1000,
    100_000,
    100_000,
    torrent.ratioRaw ?? 0,
    0,
    0,
    0,
    torrent.category,
    0,
    0,
    0,
    torrent.seeds ?? 0,
    1,
    0,
    0,
    '',
    '',
    '',
    '',
    1_700_000_000,
    1_700_003_600,
    '',
    '/downloads',
  ];
}

function utorrentStubs(torrents: FakeUTorrentTorrent[]): Mapping[] {
  const stubs: Mapping[] = [
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/gui/token.html' },
      response: {
        status: 200,
        body: `<html><div id='token'>utoken</div></html>`,
        headers: { 'Content-Type': 'text/html', 'Set-Cookie': 'GUID=guid; Path=/' },
      },
    },
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/gui/', queryParameters: { list: { equalTo: '1' } } },
      response: {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ torrents: torrents.map(row), label: [] }),
      },
    },
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/gui/', queryParameters: { action: { equalTo: 'stop' } } },
      response: { status: 200, headers: { 'Content-Type': 'application/json' }, body: '{}' },
    },
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/gui/', queryParameters: { action: { equalTo: 'removetorrent' } } },
      response: { status: 200, headers: { 'Content-Type': 'application/json' }, body: '{}' },
    },
  ];

  for (const torrent of torrents) {
    stubs.push({
      priority: 1,
      request: {
        method: 'GET',
        urlPath: '/gui/',
        queryParameters: { action: { equalTo: 'getprops' }, hash: { equalTo: torrent.hash } },
      },
      response: {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          props: [{
            hash: torrent.hash,
            trackers: (torrent.trackers ?? []).join('\r\n'),
            pex: torrent.isPrivate ? -1 : 1,
          }],
        }),
      },
    });
  }

  return stubs;
}

async function hashesByAction(dlc: WireMockClient, action: string): Promise<string[]> {
  const requests = await dlc.findRequests({ method: 'GET', urlPath: '/gui/' });
  const hashes = new Set<string>();
  for (const request of requests) {
    const url = new URL(request.url, 'http://stub');
    if (url.searchParams.get('action') === action) {
      const hash = url.searchParams.get('hash');
      if (hash) {
        hashes.add(hash.toLowerCase());
      }
    }
  }
  return [...hashes].sort();
}

test.describe.serial('uTorrent seeding rule filters', () => {
  const dlc = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);
  let token: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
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

  test('applies tracker, privacy, min seeders, max ratio and priority to uTorrent torrents', async ({}, testInfo) => {
    test.setTimeout(180_000);
    const clientId = await createClient();
    const ruleIds: string[] = [];

    const trackerMatch = { hash: 'c1'.repeat(20), name: 'ut-tracker-match', category: 'ut-tracker', trackers: ['http://tracker-a.example/announce'] };
    const trackerControl = { hash: 'c2'.repeat(20), name: 'ut-tracker-control', category: 'ut-tracker', trackers: ['http://tracker-b.example/announce'] };
    const privacyMatch = { hash: 'c3'.repeat(20), name: 'ut-privacy-match', category: 'ut-privacy', isPrivate: true };
    const privacyControl = { hash: 'c4'.repeat(20), name: 'ut-privacy-control', category: 'ut-privacy', isPrivate: false };
    const minSeedersMatch = { hash: 'c5'.repeat(20), name: 'ut-minseeders-match', category: 'ut-minseeders', seeds: 5 };
    const minSeedersControl = { hash: 'c6'.repeat(20), name: 'ut-minseeders-control', category: 'ut-minseeders', seeds: 4 };
    const maxRatioMatch = { hash: 'c7'.repeat(20), name: 'ut-ratio-match', category: 'ut-ratio', ratioRaw: 2000 };
    const maxRatioControl = { hash: 'c8'.repeat(20), name: 'ut-ratio-control', category: 'ut-ratio', ratioRaw: 500 };
    const priorityStop = { hash: 'c9'.repeat(20), name: 'ut-priority-stop-first', category: 'ut-prio-stop' };
    const priorityDelete = { hash: 'ca'.repeat(20), name: 'ut-priority-delete-first', category: 'ut-prio-del' };

    const torrents = [
      trackerMatch,
      trackerControl,
      privacyMatch,
      privacyControl,
      minSeedersMatch,
      minSeedersControl,
      maxRatioMatch,
      maxRatioControl,
      priorityStop,
      priorityDelete,
    ];

    try {
      await dlc.resetAll();
      await dlc.stubMany(utorrentStubs(torrents));

      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'ut tracker rule',
        categories: [trackerMatch.category],
        trackerPatterns: ['tracker-a.example'],
        maxSeedTime: 0,
        deleteSourceFiles: false,
        priority: 1,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'ut privacy rule',
        categories: [privacyMatch.category],
        privacyType: 'Private',
        maxSeedTime: 0,
        deleteSourceFiles: false,
        priority: 2,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'ut min seeders rule',
        categories: [minSeedersMatch.category],
        minSeeders: 5,
        maxSeedTime: 0,
        deleteSourceFiles: false,
        priority: 3,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'ut max ratio rule',
        categories: [maxRatioMatch.category],
        maxRatio: 1,
        minSeedTime: 0,
        maxSeedTime: -1,
        deleteSourceFiles: false,
        priority: 4,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'ut priority stop',
        categories: [priorityStop.category],
        maxSeedTime: 0,
        action: 'Stop',
        deleteSourceFiles: false,
        priority: 5,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'ut priority delete',
        categories: [priorityStop.category],
        maxSeedTime: 0,
        action: 'Delete',
        deleteSourceFiles: false,
        priority: 6,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'ut priority delete first',
        categories: [priorityDelete.category],
        maxSeedTime: 0,
        action: 'Delete',
        deleteSourceFiles: false,
        priority: 7,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'ut priority stop second',
        categories: [priorityDelete.category],
        maxSeedTime: 0,
        action: 'Stop',
        deleteSourceFiles: false,
        priority: 8,
      }));

      await runJob(token, 'DownloadCleaner');

      expect(await hashesByAction(dlc, 'removetorrent'), 'the matching torrents were not removed').toEqual([
        trackerMatch.hash,
        privacyMatch.hash,
        minSeedersMatch.hash,
        maxRatioMatch.hash,
        priorityDelete.hash,
      ].sort());
      expect(await hashesByAction(dlc, 'stop'), 'the stop-first torrent was not stopped').toEqual([
        priorityStop.hash,
      ]);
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

  async function createClient(): Promise<string> {
    const res = await createDownloadClient(token, {
      enabled: true,
      name: `uTorrent rule filters e2e ${Date.now()}`,
      typeName: 'uTorrent',
      host: TEST_CONFIG.mocks.downloadClientUrl,
      username: 'admin',
      password: 'admin',
    });
    expect(res.status, `createDownloadClient: ${res.status}`).toBeLessThan(300);
    return (await res.json()).id as string;
  }
});
