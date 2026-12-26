import { join, resolve } from 'node:path';
import { rmSync } from 'node:fs';
import { loginAndGetToken, createDownloadClient, runJob, updateUnlinkedConfig } from '../helpers/app-api';
import {
  CleanerConfigSnapshot,
  clearDownloadClients,
  deleteClient,
  enableDownloadCleaner,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { buildSingleFileTorrent, chmodIgnoringEPERM, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { RTorrentDriver } from '../helpers/torrent-clients/rtorrent';
import { test, expect } from '@playwright/test';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const RTORRENT_DOWNLOADS = join(HOST_DOWNLOADS, 'rtorrent');
const CLIENT_DOWNLOADS = '/downloads';
const ANNOUNCE = 'http://127.0.0.1:6969/announce';

const rtorrent = new RTorrentDriver();

async function waitForSeeding(infoHash: string, category: string, timeoutMs = 30_000): Promise<void> {
  const start = Date.now();
  let state: number | undefined;
  let complete: number | undefined;
  let label: string | undefined;
  while (Date.now() - start < timeoutMs) {
    state = await rtorrent.getState(infoHash);
    complete = await rtorrent.getComplete(infoHash);
    label = await rtorrent.getLabel(infoHash);
    if (state === 1 && complete === 1 && label === category) {
      return;
    }
    await new Promise((resolve) => setTimeout(resolve, 500));
  }
  throw new Error(`torrent ${infoHash} is in state ${state}, complete ${complete}, with label ${label}`);
}

test.describe.serial('rTorrent single-file unlinked cleanup', () => {
  let token: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  let clientId: string | undefined;
  let torrentPath: string | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    mkdirShared(HOST_DOWNLOADS);
    mkdirShared(RTORRENT_DOWNLOADS);
    resetDirectory(RTORRENT_DOWNLOADS);
    await rtorrent.ready();
    await rtorrent.clearAllTorrents();
  });

  test.afterEach(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => rtorrent.clearAllTorrents(),
      async () => {
        if (torrentPath) {
          rmSync(torrentPath, { force: true });
          torrentPath = undefined;
        }
      },
      () => deleteClient(token, clientId),
    ]);
    clientId = undefined;
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [() => restoreDownloadCleaner(token, previousCleaner)]);
  });

  test('unlinked cleanup resolves the real path of a single-file torrent', async () => {
    test.setTimeout(120_000);
    chmodIgnoringEPERM(RTORRENT_DOWNLOADS, 0o777);

    const id = Date.now().toString(36);
    const fileName = `single-unlinked-${id}.mkv`;
    const category = `rt-single-${id}`;
    const target = `cleanuparr-rt-unlinked-${id}`;
    const fx = buildSingleFileTorrent(RTORRENT_DOWNLOADS, fileName, 32_768, ANNOUNCE);
    torrentPath = fx.contentPath;
    await rtorrent.addSeedingTorrent({
      metainfo: fx.metainfo,
      savePath: CLIENT_DOWNLOADS,
      category,
      name: fx.name,
      infoHash: fx.infoHash,
    });
    await waitForSeeding(fx.infoHash, category);

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: `rTorrent single file unlinked ${id}`,
      typeName: rtorrent.typeName,
      host: rtorrent.cleanuparrHost,
      username: rtorrent.username,
      password: rtorrent.password,
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: '/e2e-downloads/rtorrent',
    });
    expect(createRes.status, await createRes.text()).toBeLessThan(300);
    clientId = (await createRes.json()).id;

    const unlinkedRes = await updateUnlinkedConfig(token, clientId!, {
      enabled: true,
      targetCategory: target,
      useTag: false,
      recheckHardLinksBeforeCleanup: false,
      ignoredRootDirs: [],
      categories: [category],
    });
    expect(unlinkedRes.ok, `updateUnlinkedConfig: ${unlinkedRes.status} ${await unlinkedRes.text()}`).toBe(true);

    await runJob(token, 'DownloadCleaner');

    await expect
      .poll(() => rtorrent.getLabel(fx.infoHash), {
        message: 'the single-file unlinked torrent was not moved',
        timeout: 30_000,
      })
      .toBe(target);
  });
});
