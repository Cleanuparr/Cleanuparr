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

interface FakeRTorrentTorrent {
  hash: string;
  name: string;
  category: string;
  isPrivate?: boolean;
  ratioMilli?: number;
  finishedSecondsAgo?: number;
  trackers?: string[];
}

function xmlString(value: string): string {
  return `<value><string>${value}</string></value>`;
}

function xmlInt(value: number): string {
  return `<value><i8>${value}</i8></value>`;
}

function xmlResponse(inner: string): string {
  return `<?xml version="1.0"?><methodResponse><params><param>${inner}</param></params></methodResponse>`;
}

function torrentRow(torrent: FakeRTorrentTorrent): string {
  const finished = Math.floor(Date.now() / 1000) - (torrent.finishedSecondsAgo ?? 3600);
  const values = [
    xmlString(torrent.hash),
    xmlString(torrent.name),
    xmlInt(torrent.isPrivate ? 1 : 0),
    xmlInt(32_768),
    xmlInt(32_768),
    xmlInt(0),
    xmlInt(torrent.ratioMilli ?? 0),
    xmlInt(1),
    xmlInt(1),
    xmlInt(finished),
    xmlString(torrent.category),
    xmlString(`/downloads/${torrent.category}/${torrent.name}`),
    xmlString(`/downloads/${torrent.category}`),
    xmlInt(1),
    xmlInt(1),
  ];
  return `<value><array><data>${values.join('')}</data></array></value>`;
}

function trackerListXml(urls: string[]): string {
  const rows = urls.map((url) => `<value><array><data>${xmlString(url)}</data></array></value>`).join('');
  return `<value><array><data>${rows}</data></array></value>`;
}

function methodStub(method: string, responseBody: string, contains?: string): Mapping {
  const bodyPatterns: Array<Record<string, unknown>> = [{ contains: `<methodName>${method}</methodName>` }];
  if (contains) {
    bodyPatterns.push({ contains });
  }
  return {
    priority: 1,
    request: { method: 'POST', urlPath: '/RPC2', bodyPatterns },
    response: { status: 200, headers: { 'Content-Type': 'text/xml' }, body: responseBody },
  };
}

function rTorrentStubs(torrents: FakeRTorrentTorrent[]): Mapping[] {
  const rows = torrents.map(torrentRow).join('');
  const stubs: Mapping[] = [
    methodStub('d.multicall2', xmlResponse(`<value><array><data>${rows}</data></array></value>`)),
    methodStub('d.stop', xmlResponse(xmlString('0'))),
    methodStub('d.erase', xmlResponse(xmlString('0'))),
  ];
  for (const torrent of torrents) {
    stubs.push(methodStub('t.multicall', xmlResponse(trackerListXml(torrent.trackers ?? [])), torrent.hash));
  }
  return stubs;
}

function calledHashes(requests: Array<{ body?: string }>, method: string, hashes: string[]): string[] {
  return hashes.filter((hash) => requests.some((request) =>
    (request.body ?? '').includes(`<methodName>${method}</methodName>`)
    && (request.body ?? '').includes(hash.toUpperCase())));
}

test.describe.serial('rTorrent seeding rule filters', () => {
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

  test('applies tracker, privacy, min seed time, max ratio and priority to rTorrent torrents', async ({}, testInfo) => {
    test.setTimeout(180_000);
    const clientId = await createClient();
    const ruleIds: string[] = [];

    const trackerMatch = { hash: 'b1'.repeat(20), name: 'rt-tracker-match', category: 'rt-tracker', trackers: ['http://tracker-a.example/announce'] };
    const trackerControl = { hash: 'b2'.repeat(20), name: 'rt-tracker-control', category: 'rt-tracker', trackers: ['http://tracker-b.example/announce'] };
    const privacyMatch = { hash: 'b3'.repeat(20), name: 'rt-privacy-match', category: 'rt-privacy', isPrivate: true };
    const privacyControl = { hash: 'b4'.repeat(20), name: 'rt-privacy-control', category: 'rt-privacy', isPrivate: false };
    const minSeedTimeMatch = { hash: 'b5'.repeat(20), name: 'rt-mintime-match', category: 'rt-mintime', finishedSecondsAgo: 7200 };
    const minSeedTimeControl = { hash: 'b6'.repeat(20), name: 'rt-mintime-control', category: 'rt-mintime', finishedSecondsAgo: 60 };
    const maxRatioMatch = { hash: 'b7'.repeat(20), name: 'rt-ratio-match', category: 'rt-ratio', ratioMilli: 2000 };
    const maxRatioControl = { hash: 'b8'.repeat(20), name: 'rt-ratio-control', category: 'rt-ratio', ratioMilli: 500 };
    const priorityStop = { hash: 'b9'.repeat(20), name: 'rt-priority-stop-first', category: 'rt-prio-stop' };
    const priorityDelete = { hash: 'ba'.repeat(20), name: 'rt-priority-delete-first', category: 'rt-prio-del' };

    const torrents = [
      trackerMatch,
      trackerControl,
      privacyMatch,
      privacyControl,
      minSeedTimeMatch,
      minSeedTimeControl,
      maxRatioMatch,
      maxRatioControl,
      priorityStop,
      priorityDelete,
    ];

    try {
      await dlc.resetAll();
      await dlc.stubMany(rTorrentStubs(torrents));

      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'rt tracker rule',
        categories: [trackerMatch.category],
        trackerPatterns: ['tracker-a.example'],
        maxSeedTime: 0,
        deleteSourceFiles: false,
        priority: 1,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'rt privacy rule',
        categories: [privacyMatch.category],
        privacyType: 'Private',
        maxSeedTime: 0,
        deleteSourceFiles: false,
        priority: 2,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'rt min seed time rule',
        categories: [minSeedTimeMatch.category],
        maxRatio: 0,
        minSeedTime: 1,
        maxSeedTime: -1,
        deleteSourceFiles: false,
        priority: 3,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'rt max ratio rule',
        categories: [maxRatioMatch.category],
        maxRatio: 1,
        minSeedTime: 0,
        maxSeedTime: -1,
        deleteSourceFiles: false,
        priority: 4,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'rt priority stop',
        categories: [priorityStop.category],
        maxSeedTime: 0,
        action: 'Stop',
        deleteSourceFiles: false,
        priority: 5,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'rt priority delete',
        categories: [priorityStop.category],
        maxSeedTime: 0,
        action: 'Delete',
        deleteSourceFiles: false,
        priority: 6,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'rt priority delete first',
        categories: [priorityDelete.category],
        maxSeedTime: 0,
        action: 'Delete',
        deleteSourceFiles: false,
        priority: 7,
      }));
      ruleIds.push(await addSeedingRule(token, clientId, {
        name: 'rt priority stop second',
        categories: [priorityDelete.category],
        maxSeedTime: 0,
        action: 'Stop',
        deleteSourceFiles: false,
        priority: 8,
      }));

      await runJob(token, 'DownloadCleaner');

      const requests = await dlc.findRequests({ method: 'POST', urlPath: '/RPC2' });
      const hashes = torrents.map((entry) => entry.hash);
      expect(calledHashes(requests, 'd.erase', hashes).sort(), 'the matching torrents were not removed').toEqual([
        trackerMatch.hash,
        privacyMatch.hash,
        minSeedTimeMatch.hash,
        maxRatioMatch.hash,
        priorityDelete.hash,
      ].sort());
      expect(calledHashes(requests, 'd.stop', hashes).sort(), 'the stop-first torrent was not stopped').toEqual([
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
      name: `rTorrent rule filters e2e ${Date.now()}`,
      typeName: 'rTorrent',
      host: TEST_CONFIG.mocks.downloadClientUrl,
      urlBase: '/RPC2',
      username: 'admin',
      password: 'admin',
    });
    expect(res.status, `createDownloadClient: ${res.status}`).toBeLessThan(300);
    return (await res.json()).id as string;
  }
});
