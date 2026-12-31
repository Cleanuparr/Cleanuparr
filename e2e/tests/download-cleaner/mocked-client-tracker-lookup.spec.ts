import { randomBytes } from 'node:crypto';
import { test, expect } from '@playwright/test';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  getDownloadCleanerConfig,
  runJob,
  updateDeadTorrentConfig,
  updateDownloadCleanerConfig,
  updateUnlinkedConfig,
} from '../helpers/app-api';
import { addSeedingRule, deleteClient, requireOk, runCleanup } from '../helpers/download-cleaner';
import { WireMockClient, type Mapping } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG, farFutureCron } from '../helpers/test-config';

function qbitTorrent(hash: string, category: string): Record<string, unknown> {
  return {
    hash,
    name: `torrent-${hash.slice(0, 6)}`,
    size: 1000,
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
    downloaded: 1000,
    total_size: 1000,
    num_complete: 0,
  };
}

function qbitMappings(hash: string, category: string): Mapping[] {
  return [
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/api/v2/torrents/info' },
      response: { status: 200, jsonBody: [qbitTorrent(hash, category)] },
    },
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/api/v2/torrents/properties' },
      response: { status: 200, jsonBody: { save_path: '/downloads', total_size: 1000, is_private: false } },
    },
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/api/v2/torrents/trackers' },
      response: {
        status: 200,
        jsonBody: [{ url: 'http://tracker.example/announce', status: 2, num_peers: 0, num_seeds: 0, msg: '' }],
      },
    },
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/api/v2/torrents/files' },
      response: { status: 200, jsonBody: [] },
    },
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/api/v2/torrents/categories' },
      response: { status: 200, jsonBody: {} },
    },
    {
      priority: 1,
      request: { method: 'POST', urlPathPattern: '/api/v2/torrents/.*' },
      response: { status: 200, body: '' },
    },
  ];
}

function xmlValue(value: string | number): string {
  return `<value>${typeof value === 'number' ? `<i8>${value}</i8>` : `<string>${value}</string>`}</value>`;
}

function xmlMethodStub(method: string, valueXml: string): Mapping {
  return {
    request: {
      method: 'POST',
      urlPath: '/RPC2',
      bodyPatterns: [{ contains: `<methodName>${method}</methodName>` }],
    },
    response: {
      status: 200,
      headers: { 'Content-Type': 'text/xml' },
      body: `<?xml version="1.0"?><methodResponse><params><param>${valueXml}</param></params></methodResponse>`,
    },
  };
}

function rtorrentRow(hash: string, name: string, category: string): string {
  const fields: Array<string | number> = [
    hash,
    name,
    0,
    1000,
    1000,
    0,
    0,
    1,
    1,
    0,
    category,
    '/downloads',
    '/downloads',
    0,
    1,
  ];
  return `<value><array><data>${fields.map(xmlValue).join('')}</data></array></value>`;
}

function rtorrentMappings(hash: string, category: string): Mapping[] {
  return [
    xmlMethodStub(
      'd.multicall2',
      `<value><array><data>${rtorrentRow(hash, `torrent-${hash.slice(0, 6)}`, category)}</data></array></value>`,
    ),
    xmlMethodStub(
      't.multicall',
      `<value><array><data><value><array><data><value><string>http://tracker.example/announce</string></value></data></array></value></data></array></value>`,
    ),
    xmlMethodStub('d.erase', '<value><i8>0</i8></value>'),
  ];
}

async function rtorrentRequests(dlc: WireMockClient): Promise<string[]> {
  const requests = await dlc.findRequests({ method: 'POST', urlPath: '/RPC2' });
  return requests.map((request) => request.body ?? '');
}

test.describe.serial('Download Cleaner tracker lookup requirements', () => {
  const dlc = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);
  let token: string;
  let originalCleaner: Record<string, unknown>;
  let clientId: string | undefined;

  async function resetCleaner(ignoredDownloads: string[] = []): Promise<void> {
    await requireOk(
      updateDownloadCleanerConfig(token, {
        enabled: true,
        cronExpression: farFutureCron(),
        useAdvancedScheduling: true,
        ignoredDownloads,
      }),
      'updateDownloadCleanerConfig',
    );
  }

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    originalCleaner = await (await getDownloadCleanerConfig(token)).json();
    await resetCleaner();
    await dlc.waitReady();
    await dlc.resetAll();
    for (const client of await listDownloadClients(token)) {
      await deleteClient(token, client.id);
    }
  });

  test.afterEach(async ({}, testInfo) => {
    const createdClientId = clientId;
    clientId = undefined;
    await runCleanup(testInfo, [
      () => deleteClient(token, createdClientId),
      () => dlc.resetAll(),
      () => resetCleaner(),
    ]);
  });

  test.afterAll(async () => {
    await requireOk(updateDownloadCleanerConfig(token, originalCleaner), 'restoreDownloadCleaner');
  });

  async function createQbitClient(name: string): Promise<string> {
    const res = await createDownloadClient(token, {
      enabled: true,
      name,
      typeName: 'qBittorrent',
      host: TEST_CONFIG.mocks.downloadClientUrl,
    });
    expect(res.status, `createDownloadClient: ${res.status}`).toBeLessThan(300);
    clientId = (await res.json()).id as string;
    return clientId;
  }

  async function createRtorrentClient(name: string): Promise<string> {
    const res = await createDownloadClient(token, {
      enabled: true,
      name,
      typeName: 'rTorrent',
      host: TEST_CONFIG.mocks.downloadClientUrl,
      username: 'admin',
      password: 'admin',
      urlBase: '/RPC2',
    });
    expect(res.status, `createDownloadClient: ${res.status}`).toBeLessThan(300);
    clientId = (await res.json()).id as string;
    return clientId;
  }

  test('qBittorrent: unlinked setting skips trackers and still changes the category', async () => {
    test.setTimeout(120_000);
    const hash = randomBytes(20).toString('hex');
    const category = 'unlinked-source';
    const target = 'unlinked-target';
    await dlc.stubMany(qbitMappings(hash, category));
    const id = await createQbitClient('qBittorrent unlinked tracker lookup e2e');
    const unlinked = await updateUnlinkedConfig(token, id, {
      enabled: true,
      targetCategory: target,
      useTag: false,
      recheckHardLinksBeforeCleanup: false,
      ignoredRootDirs: [],
      categories: [category],
    });
    expect(unlinked.ok, `updateUnlinkedConfig: ${unlinked.status}`).toBe(true);

    await runJob(token, 'DownloadCleaner');

    expect(await dlc.findRequests({ method: 'GET', urlPath: '/api/v2/torrents/trackers' })).toHaveLength(0);
    const setCategory = await dlc.findRequests({ method: 'POST', urlPath: '/api/v2/torrents/setCategory' });
    expect(setCategory.some((request) => (request.body ?? '').includes(hash) && (request.body ?? '').includes(target))).toBe(true);
  });

  test('qBittorrent: seeding rule without tracker patterns skips trackers and still deletes', async () => {
    test.setTimeout(120_000);
    const hash = randomBytes(20).toString('hex');
    const category = 'rule-source';
    await dlc.stubMany(qbitMappings(hash, category));
    const id = await createQbitClient('qBittorrent rule tracker lookup e2e');
    await addSeedingRule(token, id, {
      name: 'no tracker patterns',
      categories: [category],
      maxRatio: 0,
      minSeedTime: 0,
      maxSeedTime: -1,
      deleteSourceFiles: false,
    });

    await runJob(token, 'DownloadCleaner');

    expect(await dlc.findRequests({ method: 'GET', urlPath: '/api/v2/torrents/trackers' })).toHaveLength(0);
    const deletes = await dlc.findRequests({ method: 'POST', urlPath: '/api/v2/torrents/delete' });
    expect(deletes.some((request) => (request.body ?? '').includes(hash))).toBe(true);
    expect(await dlc.findRequests({ method: 'GET', urlPath: '/api/v2/torrents/files' })).toHaveLength(0);
  });

  test('qBittorrent: seeding rule with a tracker pattern requests trackers', async () => {
    test.setTimeout(120_000);
    const hash = randomBytes(20).toString('hex');
    const category = 'rule-tracker';
    await dlc.stubMany(qbitMappings(hash, category));
    const id = await createQbitClient('qBittorrent tracker pattern e2e');
    await addSeedingRule(token, id, {
      name: 'tracker pattern',
      categories: [category],
      trackerPatterns: ['tracker.example'],
      maxRatio: 999,
      minSeedTime: 0,
      maxSeedTime: -1,
    });

    await runJob(token, 'DownloadCleaner');

    expect(await dlc.findRequests({ method: 'GET', urlPath: '/api/v2/torrents/trackers' })).toHaveLength(1);
  });

  test('qBittorrent: ignore entry requests trackers', async () => {
    test.setTimeout(120_000);
    const hash = randomBytes(20).toString('hex');
    const category = 'ignore-category';
    await dlc.stubMany(qbitMappings(hash, category));
    const id = await createQbitClient('qBittorrent ignored tracker lookup e2e');
    await addSeedingRule(token, id, {
      name: 'ignore entry rule',
      categories: [category],
      maxRatio: 999,
      minSeedTime: 0,
      maxSeedTime: -1,
    });
    await resetCleaner([hash]);

    await runJob(token, 'DownloadCleaner');

    expect(await dlc.findRequests({ method: 'GET', urlPath: '/api/v2/torrents/trackers' })).toHaveLength(1);
  });

  test('qBittorrent: dead torrent setting requests trackers', async () => {
    test.setTimeout(120_000);
    const hash = randomBytes(20).toString('hex');
    const category = 'dead-category';
    await dlc.stubMany(qbitMappings(hash, category));
    const id = await createQbitClient('qBittorrent dead tracker lookup e2e');
    const config = await updateDeadTorrentConfig(token, id, {
      enabled: true,
      targetCategory: 'cleanuparr-dead',
      useTag: false,
      ignoreSeeders: false,
      maxStrikes: 3,
      categories: [category],
    });
    expect(config.status, `updateDeadTorrentConfig: ${config.status}`).toBe(200);

    await runJob(token, 'DownloadCleaner');

    expect(await dlc.findRequests({ method: 'GET', urlPath: '/api/v2/torrents/trackers' })).toHaveLength(1);
  });

  test('rTorrent: seeding rule without tracker patterns skips the tracker multicall and still deletes', async () => {
    test.setTimeout(120_000);
    const hash = randomBytes(20).toString('hex').toUpperCase();
    const category = 'rt-rule-source';
    await dlc.stubMany(rtorrentMappings(hash, category));
    const id = await createRtorrentClient('rTorrent rule tracker lookup e2e');
    await addSeedingRule(token, id, {
      name: 'no tracker patterns',
      categories: [category],
      maxRatio: 0,
      minSeedTime: 0,
      maxSeedTime: -1,
      deleteSourceFiles: false,
    });

    await runJob(token, 'DownloadCleaner');

    const bodies = await rtorrentRequests(dlc);
    expect(bodies.some((body) => body.includes('t.multicall'))).toBe(false);
    expect(bodies.some((body) => body.includes('<methodName>d.erase</methodName>') && body.includes(hash))).toBe(true);
  });

  test('rTorrent: seeding rule with a tracker pattern requests one tracker multicall', async () => {
    test.setTimeout(120_000);
    const hash = randomBytes(20).toString('hex').toUpperCase();
    const category = 'rt-rule-tracker';
    await dlc.stubMany(rtorrentMappings(hash, category));
    const id = await createRtorrentClient('rTorrent tracker pattern e2e');
    await addSeedingRule(token, id, {
      name: 'tracker pattern',
      categories: [category],
      trackerPatterns: ['tracker.example'],
      maxRatio: 999,
      minSeedTime: 0,
      maxSeedTime: -1,
    });

    await runJob(token, 'DownloadCleaner');

    const bodies = await rtorrentRequests(dlc);
    expect(bodies.filter((body) => body.includes('t.multicall'))).toHaveLength(1);
  });
});
