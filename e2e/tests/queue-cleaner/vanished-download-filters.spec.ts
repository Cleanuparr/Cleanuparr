import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import type { Mapping, MockServers } from '../helpers/mocks';
import {
  cleanupQueueCheckEnvironment,
  eventsFor,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubArrQueue,
  uniqueHash,
  waitForEventCount,
  type QueueRecordSpec,
} from '../helpers/queue-check';
import { farFutureCron, test, expect, TEST_CONFIG } from '../fixtures/base';

let baselineQc: Record<string, unknown>;
let baselineSonarrStrikes: number;
let token: string;
let admin: CleanuparrApi;

async function setQueueCleaner(failedImport: Record<string, unknown>): Promise<void> {
  const res = await admin.queueCleaner.updateConfig({
    ...baselineQc,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ignoredDownloads: [],
    processNoContentId: false,
    downloadingMetadataMaxStrikes: 0,
    failedImport: {
      ...(baselineQc.failedImport as Record<string, unknown>),
      maxStrikes: 3,
      skipIfNotFoundInClient: true,
      patternMode: 'Exclude',
      patterns: [],
      forceImport: false,
      ignorePrivate: false,
      deletePrivate: false,
      changeCategory: false,
      ...failedImport,
    },
  });
  expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
}

function failedImportRecord(id: number, title: string, downloadId: string): QueueRecordSpec {
  return {
    id,
    title,
    downloadId,
    seriesId: 9,
    episodeId: 91,
    status: 'completed',
    trackedDownloadStatus: 'warning',
    trackedDownloadState: 'importFailed',
    statusMessages: [{ title, messages: ['Unable to import automatically'] }],
  };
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

function delugeVanishedStatusStubs(hash: string, scenario: string): Mapping[] {
  const request = {
    method: 'POST' as const,
    urlPath: '/json',
    bodyPatterns: [
      { matchesJsonPath: "$[?(@.method == 'web.get_torrent_status')]" },
      { matchesJsonPath: `$[?(@.params[0] == '${hash}')]` },
    ],
  };
  return [
    {
      request,
      response: { status: 200, jsonBody: { id: 1, result: delugeStatus(hash), error: null } },
      scenarioName: scenario,
      requiredScenarioState: 'Started',
      newScenarioState: 'after-first-status',
    },
    {
      request,
      response: { status: 200, jsonBody: { id: 1, result: {}, error: null } },
      scenarioName: scenario,
      requiredScenarioState: 'after-first-status',
      newScenarioState: 'Started',
    },
  ];
}

function delugeFailedFilesStub(hash: string): Mapping {
  return {
    request: {
      method: 'POST',
      urlPath: '/json',
      bodyPatterns: [
        { matchesJsonPath: "$[?(@.method == 'web.get_torrent_files')]" },
        { matchesJsonPath: `$[?(@.params[0] == '${hash}')]` },
      ],
    },
    response: { status: 500 },
  };
}

function delugeStatus(hash: string): Record<string, unknown> {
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
  };
}

function xmlValue(value: string | number): string {
  if (typeof value === 'number') {
    return `<value><i8>${value}</i8></value>`;
  }
  return `<value><string>${value}</string></value>`;
}

function xmlMethodStub(method: string, valueXml: string, hash?: string): Mapping {
  const bodyPatterns: Array<Record<string, unknown>> = [{ contains: `<methodName>${method}</methodName>` }];
  if (hash) {
    bodyPatterns.push({ contains: hash });
  }
  return {
    request: { method: 'POST', urlPath: '/RPC2', bodyPatterns },
    response: {
      status: 200,
      headers: { 'Content-Type': 'text/xml' },
      body: `<?xml version="1.0"?><methodResponse><params><param>${valueXml}</param></params></methodResponse>`,
    },
  };
}

function rTorrentTorrentStub(hash: string): Mapping {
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
  return {
    request: {
      method: 'POST',
      urlPath: '/RPC2',
      bodyPatterns: [
        { contains: '<methodName>system.multicall</methodName>' },
        { contains: hash },
      ],
    },
    response: {
      status: 200,
      headers: { 'Content-Type': 'text/xml' },
      body: `<?xml version="1.0"?><methodResponse><params><param><value><array><data>${results}</data></array></value></param></params></methodResponse>`,
    },
  };
}

const RTORRENT_NOT_FOUND_FAULT = `<?xml version="1.0"?><methodResponse><fault><value><struct><member><name>faultCode</name><value><i4>-501</i4></value></member><member><name>faultString</name><value><string>Could not find info-hash.</string></value></member></struct></value></fault></methodResponse>`;

function rTorrentFaultStub(method: string, hash: string): Mapping {
  return {
    request: {
      method: 'POST',
      urlPath: '/RPC2',
      bodyPatterns: [{ contains: `<methodName>${method}</methodName>` }, { contains: hash }],
    },
    response: {
      status: 200,
      headers: { 'Content-Type': 'text/xml' },
      body: RTORRENT_NOT_FOUND_FAULT,
    },
  };
}

function utorrentRow(hash: string): unknown[] {
  return [
    hash,
    9,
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
}

async function stubUTorrentList(mocks: MockServers, vanishedHash: string, controlHash: string): Promise<void> {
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
      response: {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ torrents: [utorrentRow(vanishedHash), utorrentRow(controlHash)], label: [] }),
      },
      scenarioName: 'utorrent-vanished-list',
      requiredScenarioState: 'Started',
      newScenarioState: 'after-first-list',
    },
    {
      request: { method: 'GET', urlPath: '/gui/', queryParameters: { list: { equalTo: '1' } } },
      response: {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ torrents: [utorrentRow(controlHash)], label: [] }),
      },
      scenarioName: 'utorrent-vanished-list',
      requiredScenarioState: 'after-first-list',
    },
  ]);
}

async function stubUTorrentTorrent(mocks: MockServers, hash: string): Promise<void> {
  await mocks.downloadClient.stubMany([
    {
      request: { method: 'GET', urlPath: '/gui/', queryParameters: { action: { equalTo: 'getprops' }, hash: { equalTo: hash } } },
      response: { status: 200, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ props: [{ hash, trackers: '', isPrivate: false }] }) },
    },
    {
      request: { method: 'GET', urlPath: '/gui/', queryParameters: { action: { equalTo: 'getfiles' }, hash: { equalTo: hash } } },
      response: { status: 200, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ files: [hash, [['video.mkv', '1000', '500', '1']]] }) },
    },
  ]);
}

test.describe.serial('Queue Cleaner vanished downloads in Deluge, rTorrent and uTorrent', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();
    const sonarrConfig = (await (await admin.arr.getConfig('sonarr')).json()) as { failedImportMaxStrikes: number };
    baselineSonarrStrikes = sonarrConfig.failedImportMaxStrikes;
  });

  test.afterEach(async () => {
    await admin.queueCleaner.updateConfig(baselineQc);
    const res = await admin.arr.updateConfig('sonarr', { failedImportMaxStrikes: baselineSonarrStrikes });
    expect(res.ok, `restore sonarr failedImportMaxStrikes: ${res.status}`).toBe(true);
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await admin.arr.updateConfig('sonarr', { failedImportMaxStrikes: baselineSonarrStrikes }).catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
  });

  test('Deluge: skipped download vanishes before its file list while control is struck', async ({ api, mocks }) => {
    test.setTimeout(120_000);
    const vanishedHash = uniqueHash();
    const controlHash = uniqueHash();
    await setupQueueCheckEnvironment(admin, {
      clientName: `deluge-vanished-${Date.now()}`,
      client: buildDownloadClientPayload('deluge', {
        name: `deluge-vanished-${Date.now()}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        password: 'pw',
      }),
    });

    await mocks.downloadClient.stubMany([
      delugeMethodStub('auth.login', true),
      delugeMethodStub('web.connected', true),
      ...delugeVanishedStatusStubs(vanishedHash, `deluge-vanished-${vanishedHash}`),
      delugeMethodStub('web.get_torrent_status', delugeStatus(controlHash), controlHash),
      delugeFailedFilesStub(vanishedHash),
      delugeMethodStub('web.get_torrent_files', {
        contents: { 'video.mkv': { type: 'file', index: 0, path: 'video.mkv', size: 1024, priority: 1 } },
        type: 'dir',
      }, controlHash),
    ]);
    await stubArrQueue(mocks, [
      failedImportRecord(8101, 'deluge-vanished', vanishedHash),
      failedImportRecord(8102, 'deluge-vanished-control', controlHash),
    ]);
    await setQueueCleaner({ skipIfNotFoundInClient: true });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'FailedImportStrike', controlHash, 3);

    expect(await eventsFor(api, 'FailedImportStrike', vanishedHash), 'a vanished Deluge download must be skipped')
      .toHaveLength(0);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 8101)).toBe(false);
  });

  test('rTorrent: skipped download vanishes before its file list while control is struck', async ({ api, mocks }) => {
    test.setTimeout(120_000);
    const vanishedHash = uniqueHash();
    const controlHash = uniqueHash();
    await setupQueueCheckEnvironment(admin, {
      clientName: `rtorrent-vanished-${Date.now()}`,
      client: buildDownloadClientPayload('rtorrent', {
        name: `rtorrent-vanished-${Date.now()}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'admin',
        urlBase: '/RPC2',
      }),
    });

    await mocks.downloadClient.stubMany([
      rTorrentTorrentStub(vanishedHash.toUpperCase()),
      rTorrentTorrentStub(controlHash.toUpperCase()),
      rTorrentFaultStub('f.multicall', vanishedHash.toUpperCase()),
      xmlMethodStub(
        'f.multicall',
        '<value><array><data><value><array><data><value><string>video.mkv</string></value><value><i8>1000</i8></value><value><i8>1</i8></value><value><i8>1</i8></value><value><i8>1</i8></value></data></array></value></data></array></value>',
        controlHash.toUpperCase(),
      ),
    ]);
    await stubArrQueue(mocks, [
      failedImportRecord(8111, 'rtorrent-vanished', vanishedHash),
      failedImportRecord(8112, 'rtorrent-vanished-control', controlHash),
    ]);
    await setQueueCleaner({ skipIfNotFoundInClient: true });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'FailedImportStrike', controlHash, 3);

    expect(await eventsFor(api, 'FailedImportStrike', vanishedHash), 'a vanished rTorrent download must be skipped')
      .toHaveLength(0);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 8111)).toBe(false);
  });

  test('rTorrent: skipped download vanishes before its tracker request while control is struck', async ({ api, mocks }) => {
    test.setTimeout(120_000);
    const vanishedHash = uniqueHash();
    const controlHash = uniqueHash();
    await setupQueueCheckEnvironment(admin, {
      clientName: `rtorrent-vanished-trackers-${Date.now()}`,
      client: buildDownloadClientPayload('rtorrent', {
        name: `rtorrent-vanished-trackers-${Date.now()}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'admin',
        urlBase: '/RPC2',
      }),
    });

    await mocks.downloadClient.stubMany([
      rTorrentTorrentStub(vanishedHash.toUpperCase()),
      rTorrentTorrentStub(controlHash.toUpperCase()),
      rTorrentFaultStub('t.multicall', vanishedHash.toUpperCase()),
      xmlMethodStub('t.multicall', '<value><array><data></data></array></value>', controlHash.toUpperCase()),
    ]);
    await stubArrQueue(mocks, [
      failedImportRecord(8113, 'rtorrent-vanished-trackers', vanishedHash),
      failedImportRecord(8114, 'rtorrent-vanished-trackers-control', controlHash),
    ]);
    await setQueueCleaner({ skipIfNotFoundInClient: true });
    await admin.queueCleaner.patch({ ignoredDownloads: ['an-unused-category'] });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'FailedImportStrike', controlHash, 3);

    expect(await eventsFor(api, 'FailedImportStrike', vanishedHash), 'a vanished rTorrent download must be skipped')
      .toHaveLength(0);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 8113)).toBe(false);
  });

  test('uTorrent: skipped download vanishes before its file list while control is struck', async ({ api, mocks }) => {
    test.setTimeout(120_000);
    const vanishedHash = uniqueHash();
    const controlHash = uniqueHash();
    await setupQueueCheckEnvironment(admin, {
      clientName: `utorrent-vanished-${Date.now()}`,
      client: buildDownloadClientPayload('utorrent', {
        name: `utorrent-vanished-${Date.now()}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'admin',
      }),
    });

    await stubUTorrentList(mocks, vanishedHash, controlHash);
    await stubUTorrentTorrent(mocks, controlHash);
    await mocks.downloadClient.stubMany([
      {
        request: { method: 'GET', urlPath: '/gui/', queryParameters: { action: { equalTo: 'getprops' }, hash: { equalTo: vanishedHash } } },
        response: { status: 200, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ props: [{ hash: vanishedHash, trackers: '', isPrivate: false }] }) },
      },
      {
        request: { method: 'GET', urlPath: '/gui/', queryParameters: { action: { equalTo: 'getfiles' }, hash: { equalTo: vanishedHash } } },
        response: { status: 404 },
      },
    ]);
    await stubArrQueue(mocks, [
      failedImportRecord(8121, 'utorrent-vanished', vanishedHash),
      failedImportRecord(8122, 'utorrent-vanished-control', controlHash),
    ]);
    await setQueueCleaner({ skipIfNotFoundInClient: true });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'FailedImportStrike', controlHash, 3);

    expect(await eventsFor(api, 'FailedImportStrike', vanishedHash), 'a vanished uTorrent download must be skipped')
      .toHaveLength(0);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 8121)).toBe(false);
  });
});
