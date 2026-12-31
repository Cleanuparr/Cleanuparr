import { randomBytes } from 'node:crypto';
import { join } from 'node:path';
import { test, expect } from '@playwright/test';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  getDownloadCleanerConfig,
  runJob,
  updateDownloadCleanerConfig,
  updateUnlinkedConfig,
} from '../helpers/app-api';
import { deleteClient, requireOk, runCleanup } from '../helpers/download-cleaner';
import { WireMockClient, type Mapping } from '../helpers/mocks/wiremock-client';
import { mkdirShared, writeFileShared } from '../helpers/shared-volume';
import { TEST_CONFIG, farFutureCron } from '../helpers/test-config';
import { resetDirectory } from '../helpers/torrent-fixtures';

const SLUG = 'vanished-unlinked';
const HOST_SLUG = join(__dirname, '..', '..', 'test-data', 'downloads', 'utorrent', SLUG);
const APP_SLUG = `/e2e-downloads/utorrent/${SLUG}`;
const CATEGORY = 'unlinked-source';
const TARGET = 'unlinked-target';
const FILE_NAME = 'control.bin';

function utorrentRow(hash: string): unknown[] {
  return [
    hash,
    9,
    `utorrent-${hash.slice(0, 6)}`,
    1000,
    1000,
    1000,
    0,
    0,
    0,
    0,
    0,
    CATEGORY,
    0,
    0,
    0,
    0,
    1,
    1,
    0,
    '',
    '',
    '',
    '',
    1_700_000_000,
    1_700_000_100,
    '',
    '/downloads',
  ];
}

function guiStub(query: Record<string, string>, jsonBody: unknown): Mapping {
  return {
    request: {
      method: 'GET',
      urlPath: '/gui/',
      queryParameters: Object.fromEntries(Object.entries(query).map(([name, value]) => [name, { equalTo: value }])),
    },
    response: { status: 200, jsonBody },
  };
}

function torrentStubs(hash: string, filesReply: unknown): Mapping[] {
  return [
    guiStub({ action: 'getprops', hash }, { props: [{ hash, trackers: '', isPrivate: false }] }),
    guiStub({ action: 'getfiles', hash }, filesReply),
  ];
}

test.describe.serial('Unlinked check skips a torrent that uTorrent no longer has', () => {
  const dlc = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);
  let token: string;
  let originalCleaner: Record<string, unknown>;
  let clientId: string | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    originalCleaner = await (await getDownloadCleanerConfig(token)).json();
    await requireOk(
      updateDownloadCleanerConfig(token, {
        enabled: true,
        cronExpression: farFutureCron(),
        useAdvancedScheduling: true,
        ignoredDownloads: [],
      }),
      'updateDownloadCleanerConfig',
    );
    await dlc.waitReady();
    await dlc.resetAll();
    for (const client of await listDownloadClients(token)) {
      await deleteClient(token, client.id);
    }
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => deleteClient(token, clientId),
      () => dlc.resetAll(),
      () => requireOk(updateDownloadCleanerConfig(token, originalCleaner), 'restoreDownloadCleaner'),
    ]);
  });

  test('keeps the label of the deleted torrent and moves the control', async () => {
    test.setTimeout(120_000);
    resetDirectory(HOST_SLUG);
    mkdirShared(HOST_SLUG);
    writeFileShared(join(HOST_SLUG, FILE_NAME), 'control');

    const vanishedHash = randomBytes(20).toString('hex');
    const controlHash = randomBytes(20).toString('hex');
    await dlc.stubMany([
      {
        request: { method: 'GET', urlPath: '/gui/token.html' },
        response: {
          status: 200,
          body: "<html><div id='token'>utoken</div></html>",
          headers: { 'Content-Type': 'text/html', 'Set-Cookie': 'GUID=guid; Path=/' },
        },
      },
      guiStub({ list: '1' }, { torrents: [utorrentRow(vanishedHash), utorrentRow(controlHash)], label: [] }),
      ...torrentStubs(vanishedHash, { build: 30470 }),
      ...torrentStubs(controlHash, { files: [controlHash, [[FILE_NAME, 1000, 1000, 2]]] }),
      guiStub({ action: 'setprops' }, { build: 30470 }),
    ]);

    const res = await createDownloadClient(token, {
      enabled: true,
      name: 'uTorrent vanished unlinked e2e',
      typeName: 'uTorrent',
      host: TEST_CONFIG.mocks.downloadClientUrl,
      username: 'admin',
      password: 'admin',
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: APP_SLUG,
    });
    expect(res.status, `createDownloadClient: ${res.status}`).toBeLessThan(300);
    const id = (await res.json()).id as string;
    clientId = id;
    await requireOk(
      updateUnlinkedConfig(token, id, {
        enabled: true,
        targetCategory: TARGET,
        useTag: false,
        recheckHardLinksBeforeCleanup: false,
        ignoredRootDirs: [],
        categories: [CATEGORY],
      }),
      'updateUnlinkedConfig',
    );

    await runJob(token, 'DownloadCleaner');

    const labelled = (await dlc.findRequests({ method: 'GET', urlPath: '/gui/' }))
      .map((request) => request.url)
      .filter((url) => url.includes('action=setprops'));
    const controlLabels = labelled
      .filter((url) => url.includes(controlHash))
      .map((url) => new URL(url, 'http://wiremock').searchParams.get('v'));
    expect(controlLabels, 'the control torrent did not get the target label once').toEqual([TARGET]);
    expect(labelled.filter((url) => url.includes(vanishedHash)), 'the deleted torrent was relabelled').toHaveLength(0);
  });
});
