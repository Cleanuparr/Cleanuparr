import { join } from 'node:path';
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
import { WireMockClient } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';
import { DelugeDriver } from '../helpers/torrent-clients/deluge';
import { TransmissionDriver } from '../helpers/torrent-clients/transmission';
import { test, expect } from '@playwright/test';

const transmission = new TransmissionDriver();
const deluge = new DelugeDriver();

test.describe.serial('Download client urlBase run', () => {
  const dlc = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);
  let token: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  let clientId: string | undefined;
  let ruleId: string | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await dlc.waitReady();
    await dlc.resetAll();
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
      () => dlc.resetAll(),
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
    expect(createRes.status).toBeLessThan(300);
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

    await dlc.stub({
      request: { method: 'POST', urlPath: '/deluge/json' },
      response: {
        proxyBaseUrl: deluge.cleanuparrHost,
        proxyUrlPrefixToRemove: '/deluge',
        // Deluge sets the path of its session cookie from this header
        additionalProxyRequestHeaders: { 'X-Deluge-Base': '/deluge/' },
      },
    });
    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: `Deluge urlBase ${slug}`,
      typeName: deluge.typeName,
      host: TEST_CONFIG.mocks.downloadClientUrl,
      urlBase: 'deluge',
      username: deluge.username,
      password: deluge.password,
    });
    expect(createRes.status).toBeLessThan(300);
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
