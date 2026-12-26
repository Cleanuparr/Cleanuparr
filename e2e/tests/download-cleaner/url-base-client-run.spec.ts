import { join } from 'node:path';
import { createServer, request as httpRequest, type Server } from 'node:http';
import { loginAndGetToken, runJob, createDownloadClient } from '../helpers/app-api';
import {
  CleanerConfigSnapshot,
  DEAD_ANNOUNCE,
  HOST_DOWNLOADS,
  addSeedingRule,
  clearDownloadClients,
  deleteClient,
  deleteRule,
  enableDownloadCleaner,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { buildFolderTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { DelugeDriver } from '../helpers/torrent-clients/deluge';
import { TransmissionDriver } from '../helpers/torrent-clients/transmission';
import { test, expect } from '@playwright/test';

const transmission = new TransmissionDriver();
const deluge = new DelugeDriver();

async function startDelugeProxy(): Promise<{ port: number; server: Server }> {
  const server = createServer((req, res) => {
    if (req.url !== '/deluge/json') {
      res.writeHead(404);
      res.end();
      return;
    }
    const upstream = httpRequest(
      {
        host: '127.0.0.1',
        port: 8112,
        path: '/json',
        method: req.method,
        headers: { ...req.headers, host: '127.0.0.1:8112' },
      },
      (upstreamRes) => {
        res.writeHead(upstreamRes.statusCode ?? 502, upstreamRes.headers);
        upstreamRes.pipe(res);
      },
    );
    upstream.on('error', () => {
      res.writeHead(502);
      res.end();
    });
    req.pipe(upstream);
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  const address = server.address();
  if (address === null || typeof address === 'string') {
    throw new Error('proxy did not bind to a TCP port');
  }
  return { port: address.port, server };
}

test.describe.serial('Download client urlBase run', () => {
  let token: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  let clientId: string | undefined;
  let ruleId: string | undefined;
  let proxy: { port: number; server: Server } | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await transmission.ready();
    await deluge.ready();
    await transmission.clearAllTorrents();
    await deluge.clearAllTorrents();
    mkdirShared(HOST_DOWNLOADS);
  });

  test.afterEach(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => transmission.clearAllTorrents(),
      () => deluge.clearAllTorrents(),
      () => deleteRule(token, ruleId),
      () => deleteClient(token, clientId),
      async () => {
        if (proxy) {
          await new Promise<void>((resolve) => proxy!.server.close(() => resolve()));
          proxy = undefined;
        }
      },
    ]);
    clientId = undefined;
    ruleId = undefined;
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [() => restoreDownloadCleaner(token, previousCleaner)]);
  });

  test('Transmission with urlBase set is cleaned in a real run', async () => {
    test.setTimeout(180_000);
    const slug = `urlbase-${Date.now().toString(36)}`;
    const hostDir = join(HOST_DOWNLOADS, 'transmission', slug);
    resetDirectory(hostDir);
    const fx = buildFolderTorrent(hostDir, 'urlbase-transmission', 32_768, DEAD_ANNOUNCE);
    await transmission.addSeedingTorrent({
      metainfo: fx.metainfo,
      savePath: `/downloads/${slug}`,
      category: slug,
      infoHash: fx.infoHash,
    });
    await expect
      .poll(async () => (await transmission.getTorrentInfo(fx.infoHash)).status, {
        message: 'Transmission never started seeding',
        timeout: 30_000,
      })
      .toBe(6);

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: `Transmission urlBase ${slug}`,
      typeName: transmission.typeName,
      host: 'http://localhost:9091',
      urlBase: 'transmission',
      username: transmission.username,
      password: transmission.password,
    });
    expect(createRes.status, await createRes.text()).toBeLessThan(300);
    clientId = (await createRes.json()).id;
    ruleId = await addSeedingRule(token, clientId!, {
      name: `transmission urlBase ${slug}`,
      categories: [slug],
      maxSeedTime: 0,
      action: 'Stop',
      deleteSourceFiles: false,
    });

    await runJob(token, 'DownloadCleaner');

    await expect
      .poll(() => transmission.isStopped(fx.infoHash), {
        message: 'the seeding rule never stopped the Transmission torrent through its urlBase',
        timeout: 30_000,
      })
      .toBe(true);
  });

  test('Deluge with urlBase set is cleaned in a real run', async () => {
    test.setTimeout(180_000);
    const slug = `urlbase-${Date.now().toString(36)}`;
    const hostDir = join(HOST_DOWNLOADS, 'deluge');
    mkdirShared(hostDir);
    const category = `dl-urlbase-${slug}`;
    const fx = buildFolderTorrent(hostDir, `urlbase-deluge-${slug}`, 32_768, DEAD_ANNOUNCE);
    await deluge.addSeedingTorrent({
      metainfo: fx.metainfo,
      savePath: '/downloads',
      category,
      name: fx.name,
      infoHash: fx.infoHash,
    });
    await expect
      .poll(() => deluge.getTorrentState(fx.infoHash), {
        message: 'Deluge never started seeding',
        timeout: 30_000,
      })
      .toBe('Seeding');

    proxy = await startDelugeProxy();
    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: `Deluge urlBase ${slug}`,
      typeName: deluge.typeName,
      host: `http://localhost:${proxy.port}`,
      urlBase: 'deluge',
      username: deluge.username,
      password: deluge.password,
    });
    expect(createRes.status, await createRes.text()).toBeLessThan(300);
    clientId = (await createRes.json()).id;
    ruleId = await addSeedingRule(token, clientId!, {
      name: `deluge urlBase ${slug}`,
      categories: [category],
      maxSeedTime: 0,
      action: 'Stop',
      deleteSourceFiles: false,
    });

    await runJob(token, 'DownloadCleaner');

    await expect
      .poll(() => deluge.isStopped(fx.infoHash), {
        message: 'the seeding rule never stopped the Deluge torrent through its urlBase',
        timeout: 30_000,
      })
      .toBe(true);
  });
});
