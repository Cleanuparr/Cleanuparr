import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload, type DownloadClientPayload } from '../helpers/api/download-client';
import type { Mapping, MockServers } from '../helpers/mocks';
import {
  cleanupQueueCheckEnvironment,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubArrQueue,
  uniqueHash,
  waitForEventCount,
} from '../helpers/queue-check';
import { farFutureCron, test, expect, TEST_CONFIG } from '../fixtures/base';

let token: string;
let admin: CleanuparrApi;

async function resetClientMappings(mocks: MockServers): Promise<void> {
  await mocks.downloadClient.resetMappings();
}

async function resetArrQueue(mocks: MockServers, records: Parameters<typeof stubArrQueue>[1]): Promise<void> {
  await mocks.arr.resetAll();
  await stubArrQueue(mocks, records);
}

async function enableQueueCleaner(overrides: Record<string, unknown> = {}): Promise<void> {
  const current = await admin.queueCleaner.getJsonConfig();
  const res = await admin.queueCleaner.updateConfig({
    ...current,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ignoredDownloads: [],
    processNoContentId: false,
    downloadingMetadataMaxStrikes: 0,
    failedImport: { ...(current.failedImport as Record<string, unknown>), maxStrikes: 0 },
    errored: { ...(current.errored as Record<string, unknown>), maxStrikes: 3, ignorePrivate: false, deletePrivate: false, changeCategory: false },
    ...overrides,
  });
  expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
}

async function createRule(kind: 'slow' | 'stall', overrides: Record<string, unknown> = {}): Promise<string> {
  const res = await admin.queueCleaner.createRule(kind, {
    name: `${kind}-client-${Date.now()}`,
    enabled: true,
    maxStrikes: 3,
    privacyType: 'Both',
    contentType: 'All',
    minCompletionPercentage: 0,
    maxCompletionPercentage: 100,
    deletePrivateTorrentsFromClient: false,
    changeCategory: false,
    resetStrikesOnProgress: false,
    ...(kind === 'stall' ? { minimumProgress: null } : {
      minSpeed: '100KB',
      maxTimeHours: 0,
      ignoreAboveSize: null,
      ignoreWhileAltSpeedActive: false,
    }),
    ...overrides,
  });
  const body = await res.text();
  expect(res.status, body).toBeLessThan(300);
  return (JSON.parse(body) as { id: string }).id;
}

async function deleteRules(): Promise<void> {
  for (const kind of ['slow', 'stall'] as const) {
    const rules = await (await admin.queueCleaner.listRules(kind)).json();
    for (const rule of rules ?? []) {
      await admin.queueCleaner.deleteRule(kind, (rule as { id: string }).id);
    }
  }
}

async function setupClientEnv(clientName: string, client: DownloadClientPayload): Promise<void> {
  await deleteRules();
  await setupQueueCheckEnvironment(admin, { clientName, client });
}

async function cleanupEnv(baselineQc: Record<string, unknown>): Promise<void> {
  await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
  await deleteRules().catch(() => undefined);
  await cleanupQueueCheckEnvironment(admin).catch(() => undefined);
}

function delugeMethodStub(method: string, result: unknown, hash?: string): Mapping {
  const bodyPatterns: Array<Record<string, unknown>> = [{ matchesJsonPath: `$[?(@.method == '${method}')]` }];
  if (hash) {
    bodyPatterns.push({ matchesJsonPath: `$[?(@.params[0] == '${hash}')]` });
  }
  return {
    request: { method: 'POST', urlPath: '/json', bodyPatterns },
    response: { status: 200, jsonBody: { id: 1, result, error: null } },
  };
}

function delugeStatus(hash: string, overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    hash,
    state: 'Downloading',
    name: `deluge-${hash.slice(0, 6)}`,
    eta: 60,
    private: false,
    total_done: 50_000,
    total_size: 100_000,
    is_finished: false,
    label: '',
    seeding_time: 0,
    ratio: 0,
    total_seeds: 0,
    trackers: [],
    download_payload_rate: 1024,
    download_location: '/downloads',
    ...overrides,
  };
}

async function stubDeluge(mocks: MockServers, status: Record<string, unknown>, hash: string): Promise<void> {
  await mocks.downloadClient.stubMany([
    delugeMethodStub('auth.login', true),
    delugeMethodStub('web.connected', true),
    delugeMethodStub('web.get_torrent_status', status, hash),
    delugeMethodStub('web.get_torrent_files', {
      contents: { 'video.mkv': { type: 'file', index: 0, path: 'video.mkv', size: 1024, priority: 1 } },
      type: 'dir',
    }, hash),
  ]);
}

function utorrentRow(hash: string, status: number, overrides: Record<string, unknown> = {}): unknown[] {
  const row: unknown[] = [
    hash,
    status,
    `utorrent-${hash.slice(0, 6)}`,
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
  for (const [key, value] of Object.entries(overrides)) {
    row[Number(key)] = value;
  }
  return row;
}

async function stubUTorrent(mocks: MockServers, hash: string, status: number, overrides: Record<string, unknown> = {}): Promise<void> {
  const row = utorrentRow(hash, status, overrides);
  await mocks.downloadClient.stubMany([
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
      response: { status: 200, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ torrents: [row], label: [] }) },
    },
    {
      request: { method: 'GET', urlPath: '/gui/', queryParameters: { action: { equalTo: 'getfiles' }, hash: { equalTo: hash } } },
      response: { status: 200, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ files: [hash, [['video.mkv', '1000', '500', '1']]] }) },
    },
    {
      request: { method: 'GET', urlPath: '/gui/', queryParameters: { action: { equalTo: 'getprops' }, hash: { equalTo: hash } } },
      response: { status: 200, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ props: [{ hash, trackers: '', isPrivate: false }] }) },
    },
    {
      request: { method: 'GET', urlPath: '/gui/', queryParameters: { action: { equalTo: 'start' }, hash: { equalTo: hash } } },
      response: { status: 200, headers: { 'Content-Type': 'application/json' }, body: '{}' },
    },
    {
      request: { method: 'GET', urlPath: '/gui/', queryParameters: { action: { equalTo: 'setprio' } } },
      response: { status: 200, headers: { 'Content-Type': 'application/json' }, body: '{}' },
    },
  ]);
}

async function stubAmule(mocks: MockServers, hash: string, status: string, overrides: Record<string, unknown> = {}): Promise<void> {
  const download = {
    hash,
    name: `amule-${hash.slice(0, 6)}`,
    size_bytes: 100_000,
    completed_bytes: 50_000,
    speed_bytes_per_second: 1024,
    status,
    category_index: 0,
    sources: { total: 5, unavailable: 0 },
    progress: { percent: 50 },
    ...overrides,
  };
  await mocks.downloadClient.stubMany([
    { request: { method: 'GET', urlPath: '/api/v1/health' }, response: { status: 200, jsonBody: { status: 'ok', ec_connected: true, snapshot_ready: true } } },
    { request: { method: 'GET', urlPath: '/api/v1/version' }, response: { status: 200, jsonBody: { amuleapi_version: '3.2.0' } } },
    { request: { method: 'POST', urlPath: '/api/v1/auth/login' }, response: { status: 200, jsonBody: { token: 'tok', role: 'admin', expires_at: 4_000_000_000 } } },
    {
      request: { method: 'GET', urlPath: '/api/v1/downloads' },
      response: { status: 200, jsonBody: { downloads: [download], total: 1 } },
    },
    {
      request: { method: 'GET', urlPath: '/api/v1/categories' },
      response: { status: 200, jsonBody: { categories: [{ index: 0, name: 'normal', save_path: '/downloads' }], total: 1 } },
    },
    {
      request: { method: 'PATCH', urlPath: `/api/v1/downloads/${hash}` },
      response: { status: 200, jsonBody: {} },
    },
  ]);
}

function xmlValue(value: string | number): string {
  if (typeof value === 'number') {
    return `<value><i8>${value}</i8></value>`;
  }
  return `<value><string>${value}</string></value>`;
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

async function stubRTorrent(mocks: MockServers, hash: string, filesXml?: string): Promise<void> {
  const fields: Array<[string, string | number]> = [
    ['d.hash', hash],
    ['d.name', `rtorrent-${hash.slice(0, 6)}`],
    ['d.is_private', 0],
    ['d.size_bytes', 100_000],
    ['d.completed_bytes', 50_000],
    ['d.down.rate', 1024],
    ['d.ratio', 0],
    ['d.state', 1],
    ['d.complete', 0],
    ['d.timestamp.finished', 0],
    ['d.custom1', ''],
    ['d.base_path', ''],
    ['d.directory', '/downloads'],
    ['d.is_active', 1],
    ['d.is_multi_file', 1],
  ];
  const results = fields
    .map(([, value]) => `<value><array><data>${xmlValue(value)}</data></array></value>`)
    .join('');
  const fileList = filesXml ?? '<value><array><data><value><array><data><value><string>video.mkv</string></value><value><i8>1000</i8></value><value><i8>1</i8></value><value><i8>1</i8></value><value><i8>1</i8></value></data></array></value></data></array></value>';
  const mappings: Mapping[] = [
    xmlMethodStub('system.multicall', `<value><array><data>${results}</data></array></value>`),
    xmlMethodStub('f.multicall', fileList),
    xmlMethodStub('t.multicall', '<value><array><data></data></array></value>'),
  ];
  await mocks.downloadClient.stubMany(mappings);
}

test.describe.serial('Queue Cleaner mocked client checks', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
  });

  test('Deluge: errored resume and reset, slow rule and stall removal', async ({ mocks }) => {
    test.setTimeout(120_000);
    const baselineQc = await admin.queueCleaner.getJsonConfig();
    const erroredHash = uniqueHash();
    const stallHash = uniqueHash();
    const clientName = `deluge-checks-${Date.now()}`;

    try {
      await setupClientEnv(clientName, buildDownloadClientPayload('deluge', {
        name: clientName,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        password: 'pw',
      }));
      await enableQueueCleaner();
      await createRule('slow');
      await createRule('stall');

      await resetClientMappings(mocks);
      await stubDeluge(mocks, delugeStatus(erroredHash, { state: 'Error', download_payload_rate: 0, eta: 0 }), erroredHash);
      await resetArrQueue(mocks, [{ id: 4101, title: 'deluge-errored', downloadId: erroredHash, seriesId: 1, episodeId: 1 }]);

      await runJob(token, 'QueueCleaner');
      await waitForEventCount(admin, 'ErroredStrike', erroredHash, 1);
      const resumeRequests = await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/json' });
      expect(resumeRequests.some((req) => (req.body ?? '').includes('core.resume_torrents')), 'Deluge resume was not called').toBe(true);

      await resetClientMappings(mocks);
      await stubDeluge(mocks, delugeStatus(erroredHash), erroredHash);
      await resetArrQueue(mocks, [{ id: 4101, title: 'deluge-errored', downloadId: erroredHash, seriesId: 1, episodeId: 1 }]);
      await runJob(token, 'QueueCleaner');
      await waitForEventCount(admin, 'StrikeReset', erroredHash, 1);
      await waitForEventCount(admin, 'SlowSpeedStrike', erroredHash, 1);

      await resetClientMappings(mocks);
      await stubDeluge(mocks, delugeStatus(stallHash, { eta: 0, download_payload_rate: 0 }), stallHash);
      await resetArrQueue(mocks, [{ id: 4102, title: 'deluge-stall', downloadId: stallHash, seriesId: 1, episodeId: 2 }]);
      for (let run = 0; run < 3; run++) {
        await runJob(token, 'QueueCleaner');
      }
      await waitForEventCount(admin, 'StalledStrike', stallHash, 3);
      await expect
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 4102), {
          message: 'the stalled Deluge download was never removed',
          timeout: 30_000,
        })
        .toBe(true);
    } finally {
      await cleanupEnv(baselineQc);
    }
  });

  test('uTorrent: errored resume and reset, slow rule strike', async ({ mocks }) => {
    test.setTimeout(120_000);
    const baselineQc = await admin.queueCleaner.getJsonConfig();
    const hash = uniqueHash();
    const clientName = `utorrent-checks-${Date.now()}`;

    try {
      await setupClientEnv(clientName, buildDownloadClientPayload('utorrent', {
        name: clientName,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'admin',
      }));
      await enableQueueCleaner();
      await createRule('slow');

      await resetClientMappings(mocks);
      await stubUTorrent(mocks, hash, 1 | 8 | 16);
      await resetArrQueue(mocks, [{ id: 4111, title: 'utorrent-errored', downloadId: hash, seriesId: 1, episodeId: 11 }]);
      await runJob(token, 'QueueCleaner');
      await waitForEventCount(admin, 'ErroredStrike', hash, 1);

      const startRequests = await mocks.downloadClient.findRequests({
        method: 'GET',
        urlPath: '/gui/',
      });
      expect(startRequests.some((req) => req.url.includes('action=start')), 'uTorrent resume was not called').toBe(true);

      await resetClientMappings(mocks);
      await stubUTorrent(mocks, hash, 1 | 8);
      await resetArrQueue(mocks, [{ id: 4111, title: 'utorrent-errored', downloadId: hash, seriesId: 1, episodeId: 11 }]);
      await runJob(token, 'QueueCleaner');
      await waitForEventCount(admin, 'StrikeReset', hash, 1);
      await waitForEventCount(admin, 'SlowSpeedStrike', hash, 1);
    } finally {
      await cleanupEnv(baselineQc);
    }
  });

  test('aMule: errored resume and reset, slow rule strike', async ({ mocks }) => {
    test.setTimeout(120_000);
    const baselineQc = await admin.queueCleaner.getJsonConfig();
    const hash = uniqueHash();
    const clientName = `amule-checks-${Date.now()}`;

    try {
      await setupClientEnv(clientName, buildDownloadClientPayload('amule', {
        name: clientName,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        password: 'admin',
      }));
      await enableQueueCleaner();
      await createRule('slow');

      await resetClientMappings(mocks);
      await stubAmule(mocks, hash, 'erroneous');
      await resetArrQueue(mocks, [{ id: 4121, title: 'amule-errored', downloadId: hash, seriesId: 1, episodeId: 21 }]);
      await runJob(token, 'QueueCleaner');
      await waitForEventCount(admin, 'ErroredStrike', hash, 1);

      const patchRequests = await mocks.downloadClient.findRequests({ method: 'PATCH' });
      expect(patchRequests.some((req) => (req.body ?? '').includes('resume')), 'aMule resume was not called').toBe(true);

      await resetClientMappings(mocks);
      await stubAmule(mocks, hash, 'downloading');
      await resetArrQueue(mocks, [{ id: 4121, title: 'amule-errored', downloadId: hash, seriesId: 1, episodeId: 21 }]);
      await runJob(token, 'QueueCleaner');
      await waitForEventCount(admin, 'StrikeReset', hash, 1);
      await waitForEventCount(admin, 'SlowSpeedStrike', hash, 1);
    } finally {
      await cleanupEnv(baselineQc);
    }
  });

  test('rTorrent: slow rule strikes and removes the download', async ({ mocks }) => {
    test.setTimeout(120_000);
    const baselineQc = await admin.queueCleaner.getJsonConfig();
    const hash = uniqueHash();
    const clientName = `rtorrent-checks-${Date.now()}`;

    try {
      await setupClientEnv(clientName, buildDownloadClientPayload('rtorrent', {
        name: clientName,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'admin',
        urlBase: '/RPC2',
      }));
      await enableQueueCleaner();
      await createRule('slow');

      await resetClientMappings(mocks);
      await stubRTorrent(mocks, hash);
      await resetArrQueue(mocks, [{ id: 4131, title: 'rtorrent-slow', downloadId: hash, seriesId: 1, episodeId: 31 }]);
      for (let run = 0; run < 3; run++) {
        await runJob(token, 'QueueCleaner');
      }
      await waitForEventCount(admin, 'SlowSpeedStrike', hash, 3);
      await expect
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 4131), {
          message: 'the slow rTorrent download was never removed',
          timeout: 30_000,
        })
        .toBe(true);
      const rpcRequests = await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/RPC2' });
      expect(rpcRequests.some((request) => (request.body ?? '').includes('t.multicall'))).toBe(false);
    } finally {
      await cleanupEnv(baselineQc);
    }
  });
});
