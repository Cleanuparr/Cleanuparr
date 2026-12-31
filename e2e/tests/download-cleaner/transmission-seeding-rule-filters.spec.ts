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

const SESSION_ID = 'transmission-rule-filters-session';

interface FakeTransmissionTorrent {
  id: number;
  hash: string;
  name: string;
  category: string;
  isPrivate?: boolean;
  trackers?: string[];
  trackerStats?: Array<{ seederCount: number }>;
  secondsSeeding?: number;
  uploadRatio?: number;
}

function torrent(spec: FakeTransmissionTorrent): Record<string, unknown> {
  const trackers = spec.trackers ?? [];
  return {
    id: spec.id,
    hashString: spec.hash,
    name: spec.name,
    status: 6,
    uploadRatio: spec.uploadRatio ?? 0,
    uploadedEver: 65_536,
    downloadedEver: 65_536,
    downloadDir: `/downloads/${spec.category}`,
    secondsSeeding: spec.secondsSeeding ?? 0,
    isFinished: true,
    isPrivate: spec.isPrivate ?? false,
    totalSize: 65_536,
    labels: [],
    trackers: trackers.map((announce, index) => ({ announce, id: index, scrape: announce, sitename: '', tier: 0 })),
    trackerStats: (spec.trackerStats ?? []).map((stats, index) => ({
      announce: trackers[index] ?? 'http://tracker.example/announce',
      seederCount: stats.seederCount,
      leecherCount: 0,
      lastAnnounceSucceeded: true,
      hasAnnounced: true,
      isBackup: false,
      tier: index,
    })),
    files: [{ name: 'data.bin', length: 1024 }],
    fileStats: [{ wanted: true, bytesCompleted: 1024, priority: 0 }],
    rateDownload: 0,
    eta: 0,
  };
}

function rpcStubs(torrents: FakeTransmissionTorrent[]): Mapping[] {
  return [
    {
      priority: 1,
      request: {
        method: 'POST',
        urlPath: '/transmission/rpc',
        headers: { 'X-Transmission-Session-Id': { equalTo: SESSION_ID } },
      },
      response: { status: 200, jsonBody: { result: 'success', arguments: { torrents: torrents.map(torrent) } } },
    },
    {
      priority: 10,
      request: { method: 'POST', urlPath: '/transmission/rpc' },
      response: { status: 409, headers: { 'X-Transmission-Session-Id': SESSION_ID } },
    },
  ];
}

interface RpcCall {
  method: string;
  arguments?: Record<string, unknown>;
}

async function rpcCalls(dlc: WireMockClient): Promise<RpcCall[]> {
  const requests = await dlc.findRequests({ method: 'POST', urlPath: '/transmission/rpc' });
  return requests.map((request) => JSON.parse(request.body ?? '{}') as RpcCall);
}

function idsFor(calls: RpcCall[], method: string): number[] {
  const ids = new Set<number>();
  for (const call of calls.filter((entry) => entry.method === method)) {
    for (const id of (call.arguments?.ids as Array<number | string> | undefined) ?? []) {
      ids.add(Number(id));
    }
  }
  return [...ids].sort((a, b) => a - b);
}

test.describe.serial('Transmission seeding rule filters', () => {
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

  test('applies tracker, privacy, min seed time, min seeders and priority to Transmission torrents', async ({}, testInfo) => {
    test.setTimeout(180_000);
    const clientId = await createClient();
    const ruleIds: string[] = [];

    const trackerMatch = { id: 101, hash: '1'.repeat(40), name: 'tracker-match', category: 'tr-tracker', trackers: ['http://tracker-a.example/announce'] };
    const trackerControl = { id: 102, hash: '2'.repeat(40), name: 'tracker-control', category: 'tr-tracker', trackers: ['http://tracker-b.example/announce'] };
    const privacyMatch = { id: 103, hash: '3'.repeat(40), name: 'privacy-match', category: 'tr-privacy', isPrivate: true };
    const privacyControl = { id: 104, hash: '4'.repeat(40), name: 'privacy-control', category: 'tr-privacy', isPrivate: false };
    const minSeedTimeMatch = { id: 105, hash: '5'.repeat(40), name: 'min-seed-time-match', category: 'tr-mintime', secondsSeeding: 7200 };
    const minSeedTimeControl = { id: 106, hash: '6'.repeat(40), name: 'min-seed-time-control', category: 'tr-mintime', secondsSeeding: 100 };
    const minSeedersMatch = { id: 107, hash: '7'.repeat(40), name: 'min-seeders-match', category: 'tr-minseeders', trackerStats: [{ seederCount: 5 }] };
    const minSeedersControl = { id: 108, hash: '8'.repeat(40), name: 'min-seeders-control', category: 'tr-minseeders', trackerStats: [{ seederCount: 4 }] };
    const priorityStop = { id: 109, hash: '9'.repeat(40), name: 'priority-stop-first', category: 'tr-prio-stop' };
    const priorityDelete = { id: 110, hash: 'a'.repeat(40), name: 'priority-delete-first', category: 'tr-prio-del' };

    const torrents = [
      trackerMatch,
      trackerControl,
      privacyMatch,
      privacyControl,
      minSeedTimeMatch,
      minSeedTimeControl,
      minSeedersMatch,
      minSeedersControl,
      priorityStop,
      priorityDelete,
    ];

    try {
      await dlc.resetAll();
      await dlc.stubMany(rpcStubs(torrents));

      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'tr tracker rule',
        categories: [trackerMatch.category],
        trackerPatterns: ['tracker-a.example'],
        maxSeedTime: 0,
        deleteSourceFiles: false,
        priority: 1,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'tr privacy rule',
        categories: [privacyMatch.category],
        privacyType: 'Private',
        maxSeedTime: 0,
        deleteSourceFiles: false,
        priority: 2,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'tr min seed time rule',
        categories: [minSeedTimeMatch.category],
        maxRatio: 0,
        minSeedTime: 1,
        maxSeedTime: -1,
        deleteSourceFiles: false,
        priority: 3,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'tr min seeders rule',
        categories: [minSeedersMatch.category],
        minSeeders: 5,
        maxSeedTime: 0,
        deleteSourceFiles: false,
        priority: 4,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'tr priority stop',
        categories: [priorityStop.category],
        maxSeedTime: 0,
        action: 'Stop',
        deleteSourceFiles: false,
        priority: 5,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'tr priority delete',
        categories: [priorityStop.category],
        maxSeedTime: 0,
        action: 'Delete',
        deleteSourceFiles: false,
        priority: 6,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'tr priority delete first',
        categories: [priorityDelete.category],
        maxSeedTime: 0,
        action: 'Delete',
        deleteSourceFiles: false,
        priority: 7,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'tr priority stop second',
        categories: [priorityDelete.category],
        maxSeedTime: 0,
        action: 'Stop',
        deleteSourceFiles: false,
        priority: 8,
      }));

      await runJob(token, 'DownloadCleaner');

      const calls = await rpcCalls(dlc);
      expect(idsFor(calls, 'torrent-remove'), 'the matching torrents were not removed').toEqual([
        trackerMatch.id,
        privacyMatch.id,
        minSeedTimeMatch.id,
        minSeedersMatch.id,
        priorityDelete.id,
      ]);
      expect(idsFor(calls, 'torrent-stop'), 'the stop-first torrent was not stopped').toEqual([priorityStop.id]);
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
      name: `Transmission rule filters e2e ${Date.now()}`,
      typeName: 'Transmission',
      host: TEST_CONFIG.mocks.downloadClientUrl,
      urlBase: 'transmission',
      username: 'transmission',
      password: 'transmission',
    });
    expect(res.status, `createDownloadClient: ${res.status}`).toBeLessThan(300);
    return (await res.json()).id as string;
  }
});
