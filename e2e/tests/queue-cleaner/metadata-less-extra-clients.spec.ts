import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import type { Mapping } from '../helpers/mocks';
import {
  cleanupQueueCheckEnvironment,
  eventsFor,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubArrQueue,
  uniqueHash,
} from '../helpers/queue-check';
import { farFutureCron, test, expect, TEST_CONFIG } from '../fixtures/base';

let token: string;
let admin: CleanuparrApi;

async function setup(clientType: 'utorrent' | 'rtorrent', clientName: string): Promise<void> {
  const client = clientType === 'utorrent'
    ? buildDownloadClientPayload('utorrent', {
        name: clientName,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'admin',
      })
    : buildDownloadClientPayload('rtorrent', {
        name: clientName,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'admin',
        urlBase: '/RPC2',
      });
  await setupQueueCheckEnvironment(admin, { clientName, client });
  const current = await admin.queueCleaner.getJsonConfig();
  const res = await admin.queueCleaner.updateConfig({
    ...current,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ignoredDownloads: [],
    processNoContentId: false,
    downloadingMetadataMaxStrikes: 0,
    failedImport: { ...(current.failedImport as Record<string, unknown>), maxStrikes: 0 },
    errored: { ...(current.errored as Record<string, unknown>), maxStrikes: 0 },
  });
  expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
}

function utorrentRow(hash: string, name: string, progress: number): unknown[] {
  return [
    hash, 9, name, 100_000, progress, 0, 0, 0, 0, 0, 0, '', 0, 0, 0, 0, 0, 0, 0,
    '', '', '', '', 1_700_000_000, 0, '', '/downloads',
  ];
}

async function stubUTorrentTwo(mocks: import('../helpers/mocks').MockServers, entries: Array<{ hash: string; name: string; progress: number; files: unknown[][] }>): Promise<void> {
  const mappings: Mapping[] = [
    {
      request: { method: 'GET', urlPath: '/gui/token.html' },
      response: { status: 200, body: `<html><div id='token'>utoken</div></html>`, headers: { 'Content-Type': 'text/html', 'Set-Cookie': 'GUID=guid; Path=/' } },
    },
    {
      request: { method: 'GET', urlPath: '/gui/', queryParameters: { list: { equalTo: '1' } } },
      response: { status: 200, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ torrents: entries.map((e) => utorrentRow(e.hash, e.name, e.progress)), label: [] }) },
    },
  ];
  for (const entry of entries) {
    mappings.push(
      {
        request: { method: 'GET', urlPath: '/gui/', queryParameters: { action: { equalTo: 'getfiles' }, hash: { equalTo: entry.hash } } },
        response: { status: 200, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ files: [entry.hash, entry.files] }) },
      },
      {
        request: { method: 'GET', urlPath: '/gui/', queryParameters: { action: { equalTo: 'getprops' }, hash: { equalTo: entry.hash } } },
        response: { status: 200, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ props: [{ hash: entry.hash, trackers: '', isPrivate: false }] }) },
      },
    );
  }
  await mocks.downloadClient.stubMany(mappings);
}

function xmlValue(value: string | number): string {
  return typeof value === 'number' ? `<value><i8>${value}</i8></value>` : `<value><string>${value}</string></value>`;
}

function xmlStub(method: string, valueXml: string, contains?: string): Mapping {
  const bodyPatterns: Array<Record<string, unknown>> = [{ contains: `<methodName>${method}</methodName>` }];
  if (contains) {
    bodyPatterns.push({ contains });
  }
  return {
    request: { method: 'POST', urlPath: '/RPC2', bodyPatterns },
    response: { status: 200, headers: { 'Content-Type': 'text/xml' }, body: `<?xml version="1.0"?><methodResponse><params><param>${valueXml}</param></params></methodResponse>` },
  };
}

async function stubRTorrentTwo(mocks: import('../helpers/mocks').MockServers, entries: Array<{ hash: string; magnet: boolean }>): Promise<void> {
  const mappings: Mapping[] = [];
  for (const entry of entries) {
    const upper = entry.hash.toUpperCase();
    const fields: Array<[string, string | number]> = [
      ['d.hash', entry.hash],
      ['d.name', `rt-${entry.hash.slice(0, 6)}`],
      ['d.is_private', 0],
      ['d.size_bytes', 100_000],
      ['d.completed_bytes', entry.magnet ? 0 : 50_000],
      ['d.down.rate', entry.magnet ? 0 : 1024],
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
    mappings.push(xmlStub('system.multicall', `<value><array><data>${results}</data></array></value>`, upper));
    mappings.push(xmlStub('t.multicall', '<value><array><data></data></array></value>', upper));
    if (entry.magnet) {
      mappings.push(xmlStub('f.multicall', '<value><array><data></data></array></value>', upper));
    } else {
      mappings.push(xmlStub(
        'f.multicall',
        '<value><array><data><value><array><data><value><string>video.mkv</string></value><value><i8>1000</i8></value><value><i8>0</i8></value><value><i8>1</i8></value><value><i8>1</i8></value></data></array></value></data></array></value>',
        upper,
      ));
    }
  }
  await mocks.downloadClient.stubMany(mappings);
}

test.describe.serial('Queue Cleaner metadata-less magnets on uTorrent and rTorrent', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
  });

  test('uTorrent: a metadata-less magnet survives while an all-files-skipped control is removed', async ({ mocks }) => {
    const baseline = await admin.queueCleaner.getJsonConfig();
    const magnet = uniqueHash();
    const control = uniqueHash();
    const clientName = `utorrent-metadata-${Date.now()}`;
    try {
      await setup('utorrent', clientName);
      await stubUTorrentTwo(mocks, [
        { hash: magnet, name: 'utorrent-magnet', progress: 0, files: [] },
        { hash: control, name: 'utorrent-control', progress: 500, files: [['video.mkv', '1000', '500', '0']] },
      ]);
      await stubArrQueue(mocks, [
        { id: 4301, title: 'utorrent-magnet', downloadId: magnet, seriesId: 1, episodeId: 1 },
        { id: 4302, title: 'utorrent-control', downloadId: control, seriesId: 1, episodeId: 2 },
      ]);

      await runJob(token, 'QueueCleaner');
      await expect
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 4302), {
          message: 'the uTorrent all-files-skipped control was never removed',
          timeout: 30_000,
        })
        .toBe(true);

      expect((await queueDeletes(mocks.arr)).some((call) => call.id === 4301), 'the metadata-less magnet was removed')
        .toBe(false);
      expect(await eventsFor(admin, 'DownloadingMetadataStrike', magnet)).toHaveLength(0);
    } finally {
      await admin.queueCleaner.updateConfig(baseline).catch(() => undefined);
      await cleanupQueueCheckEnvironment(admin).catch(() => undefined);
    }
  });

  test('rTorrent: a metadata-less magnet survives while an all-files-skipped control is removed', async ({ mocks }) => {
    const baseline = await admin.queueCleaner.getJsonConfig();
    const magnet = uniqueHash();
    const control = uniqueHash();
    const clientName = `rtorrent-metadata-${Date.now()}`;
    try {
      await setup('rtorrent', clientName);
      await stubRTorrentTwo(mocks, [
        { hash: magnet, magnet: true },
        { hash: control, magnet: false },
      ]);
      await stubArrQueue(mocks, [
        { id: 4311, title: 'rtorrent-magnet', downloadId: magnet, seriesId: 1, episodeId: 11 },
        { id: 4312, title: 'rtorrent-control', downloadId: control, seriesId: 1, episodeId: 12 },
      ]);

      await runJob(token, 'QueueCleaner');
      await expect
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 4312), {
          message: 'the rTorrent all-files-skipped control was never removed',
          timeout: 30_000,
        })
        .toBe(true);

      expect((await queueDeletes(mocks.arr)).some((call) => call.id === 4311), 'the metadata-less magnet was removed')
        .toBe(false);
      expect(await eventsFor(admin, 'DownloadingMetadataStrike', magnet)).toHaveLength(0);
    } finally {
      await admin.queueCleaner.updateConfig(baseline).catch(() => undefined);
      await cleanupQueueCheckEnvironment(admin).catch(() => undefined);
    }
  });
});
