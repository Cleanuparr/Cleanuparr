import { rmSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { test, expect } from '@playwright/test';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  getDownloadCleanerConfig,
  updateDownloadCleanerConfig,
  createSeedingRule,
  deleteSeedingRule,
  updateUnlinkedConfig,
  runJob,
} from '../helpers/app-api';
import { WireMockClient, type Mapping } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';
import { mkdirShared, writeFileShared } from '../helpers/shared-volume';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const SESSION_ID = 'transmission-seeding-session';

interface TransmissionTorrentSpec {
  id: number;
  hash: string;
  name: string;
  downloadDir: string;
  labels?: string[];
  files?: Array<{ name: string; length: number }>;
  fileStats?: Array<{ wanted: boolean; bytesCompleted: number; priority: number }>;
}

function transmissionTorrent(spec: TransmissionTorrentSpec): Record<string, unknown> {
  const files = spec.files ?? [{ name: 'data.bin', length: 1024 }];
  const fileStats = spec.fileStats ?? files.map(() => ({ wanted: true, bytesCompleted: 1024, priority: 0 }));
  return {
    id: spec.id,
    hashString: spec.hash,
    name: spec.name,
    status: 6,
    uploadRatio: 0,
    uploadedEver: 65_536,
    downloadedEver: 65_536,
    downloadDir: spec.downloadDir,
    secondsSeeding: 7200,
    isFinished: true,
    isPrivate: false,
    totalSize: 65_536,
    labels: spec.labels ?? [],
    trackers: [],
    trackerStats: [],
    files,
    fileStats,
    rateDownload: 0,
    eta: 0,
  };
}

function rpcStubs(torrents: TransmissionTorrentSpec[]): Mapping[] {
  return [
    {
      priority: 1,
      request: {
        method: 'POST',
        urlPath: '/transmission/rpc',
        headers: { 'X-Transmission-Session-Id': { equalTo: SESSION_ID } },
      },
      response: {
        status: 200,
        jsonBody: { result: 'success', arguments: { torrents: torrents.map(transmissionTorrent) } },
      },
    },
    {
      priority: 10,
      request: { method: 'POST', urlPath: '/transmission/rpc' },
      response: { status: 409, headers: { 'X-Transmission-Session-Id': SESSION_ID } },
    },
  ];
}

interface RpcRequest {
  method: string;
  arguments?: Record<string, unknown>;
}

async function rpcRequests(dlc: WireMockClient): Promise<RpcRequest[]> {
  const requests = await dlc.findRequests({ method: 'POST', urlPath: '/transmission/rpc' });
  return requests.map((request) => JSON.parse(request.body ?? '{}') as RpcRequest);
}

test.describe.serial('Transmission seeding rules and unlinked labels', () => {
  const dlc = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);
  let token: string;
  let originalCleaner: Record<string, unknown>;
  const tempDirs: string[] = [];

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
    await dlc.resetAll().catch(() => undefined);
  });

  test.afterAll(async () => {
    for (const dir of tempDirs) {
      rmSync(dir, { recursive: true, force: true });
    }
    await dlc.resetAll().catch(() => undefined);
    await updateDownloadCleanerConfig(token, originalCleaner).catch(() => undefined);
  });

  async function createTransmissionClient(name: string, downloadDirectoryTarget?: string): Promise<string> {
    const res = await createDownloadClient(token, {
      enabled: true,
      name,
      typeName: 'Transmission',
      host: TEST_CONFIG.mocks.downloadClientUrl,
      urlBase: 'transmission',
      username: 'transmission',
      password: 'transmission',
      ...(downloadDirectoryTarget
        ? { downloadDirectorySource: '/downloads', downloadDirectoryTarget }
        : {}),
    });
    expect(res.status, `createDownloadClient: ${res.status}`).toBeLessThan(300);
    return (await res.json()).id as string;
  }

  test('filters label tagsAny and tagsAll and removes matched torrents with their data', async () => {
    test.setTimeout(120_000);
    const suffix = Date.now().toString(36);
    const torrents: TransmissionTorrentSpec[] = [
      { id: 201, hash: '1'.repeat(40), name: 'tags-any-match', downloadDir: `/downloads/tags-any-${suffix}`, labels: ['alpha'] },
      { id: 202, hash: '2'.repeat(40), name: 'tags-any-miss', downloadDir: `/downloads/tags-any-${suffix}`, labels: ['gamma'] },
      { id: 203, hash: '3'.repeat(40), name: 'tags-all-match', downloadDir: `/downloads/tags-all-${suffix}`, labels: ['alpha', 'beta'] },
      { id: 204, hash: '4'.repeat(40), name: 'tags-all-miss', downloadDir: `/downloads/tags-all-${suffix}`, labels: ['alpha'] },
    ];
    await dlc.stubMany(rpcStubs(torrents));
    const clientId = await createTransmissionClient(`Transmission labels e2e ${suffix}`);
    const ruleIds: string[] = [];

    try {
      const anyRule = await createSeedingRule(token, clientId, {
        name: `tr tags any ${suffix}`,
        categories: [`tags-any-${suffix}`],
        trackerPatterns: [],
        tagsAny: ['alpha', 'delta'],
        tagsAll: [],
        privacyType: 'Both',
        maxRatio: -1,
        minSeedTime: 0,
        maxSeedTime: 0,
        minSeeders: 0,
        maxInactiveDays: -1,
        action: 'Delete',
        deleteSourceFiles: true,
      });
      expect(anyRule.status).toBe(201);
      ruleIds.push((await anyRule.json()).id);

      const allRule = await createSeedingRule(token, clientId, {
        name: `tr tags all ${suffix}`,
        categories: [`tags-all-${suffix}`],
        trackerPatterns: [],
        tagsAny: [],
        tagsAll: ['alpha', 'beta'],
        privacyType: 'Both',
        maxRatio: -1,
        minSeedTime: 0,
        maxSeedTime: 0,
        minSeeders: 0,
        maxInactiveDays: -1,
        action: 'Delete',
        deleteSourceFiles: true,
      });
      expect(allRule.status).toBe(201);
      ruleIds.push((await allRule.json()).id);

      await runJob(token, 'DownloadCleaner');

      const removals = (await rpcRequests(dlc)).filter((request) => request.method === 'torrent-remove');
      const removedIds = removals.flatMap((request) =>
        ((request.arguments?.ids as Array<number | string> | undefined) ?? []).map(Number),
      );
      expect(removedIds.sort()).toEqual([201, 203]);
      for (const removal of removals) {
        expect(removal.arguments?.['delete-local-data'], 'DeleteSourceFiles true must delete the local data').toBe(true);
      }
    } finally {
      for (const id of ruleIds) {
        await deleteSeedingRule(token, id);
      }
      await deleteDownloadClient(token, clientId);
    }
  });

  test('unlinked useTag adds the target label once and skips an already-labelled torrent', async () => {
    test.setTimeout(120_000);
    const suffix = Date.now().toString(36);
    const slug = `tr-unlinked-tag-${suffix}`;
    const category = `tr-cat-${suffix}`;
    const target = `cleanuparr-tr-tag-${suffix}`;
    const hostDir = join(HOST_DOWNLOADS, 'transmission', slug);
    tempDirs.push(hostDir);
    mkdirShared(join(hostDir, category));
    writeFileShared(join(hostDir, category, 'data.bin'), 'data');

    const torrents: TransmissionTorrentSpec[] = [
      {
        id: 301,
        hash: '5'.repeat(40),
        name: 'unlinked-unlabelled',
        downloadDir: `/downloads/${category}`,
        labels: [],
      },
      {
        id: 302,
        hash: '6'.repeat(40),
        name: 'unlinked-labelled',
        downloadDir: `/downloads/${category}`,
        labels: [target],
      },
    ];
    await dlc.stubMany(rpcStubs(torrents));
    const clientId = await createTransmissionClient(`Transmission unlinked tag e2e ${suffix}`, `/e2e-downloads/transmission/${slug}`);

    try {
      const unlinked = await updateUnlinkedConfig(token, clientId, {
        enabled: true,
        targetCategory: target,
        useTag: true,
        recheckHardLinksBeforeCleanup: false,
        ignoredRootDirs: [],
        categories: [category],
      });
      expect(unlinked.ok, `updateUnlinkedConfig: ${unlinked.status}`).toBe(true);

      await runJob(token, 'DownloadCleaner');

      const calls = await rpcRequests(dlc);
      const labelSets = calls.filter((request) => request.method === 'torrent-set');
      expect(labelSets).toHaveLength(1);
      expect(labelSets[0].arguments?.ids).toEqual([301]);
      expect(labelSets[0].arguments?.labels).toEqual([target]);
      expect(
        calls.filter((request) => request.method === 'torrent-set-location'),
        'useTag true must not relocate the download',
      ).toEqual([]);
    } finally {
      await deleteDownloadClient(token, clientId);
    }
  });
});
