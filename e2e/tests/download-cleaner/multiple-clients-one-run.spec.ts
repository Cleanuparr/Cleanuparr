import { join } from 'node:path';
import { loginAndGetToken, createDownloadClient, runJob } from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';
import {
  CleanerConfigSnapshot,
  DEAD_ANNOUNCE,
  HOST_DOWNLOADS,
  addSeedingRule,
  addSeedingTorrent,
  clearDownloadClients,
  createCleanerQBitClient,
  deleteClient,
  deleteRule,
  enableDownloadCleaner,
  eventsFor,
  isTorrentPresent,
  prepareQBit,
  resetQBitWorkspace,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { buildFolderTorrent } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { DownloadClientStubs } from '../helpers/mocks';
import { WireMockClient } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { TransmissionDriver } from '../helpers/torrent-clients/transmission';
import { test, expect } from '@playwright/test';

const QBIT_SLUG = 'qbittorrent-multi-client';
const TR_SLUG = `transmission-multi-client-${Date.now().toString(36)}`;
const QBIT_HOST = join(HOST_DOWNLOADS, 'qbittorrent', QBIT_SLUG);
const TR_HOST = join(HOST_DOWNLOADS, 'transmission', TR_SLUG);

const qbit = new QBittorrentDriver();
const transmission = new TransmissionDriver();
const brokenClient = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);

test.describe.serial('Download Cleaner with two download clients', () => {
  let token: string;
  let api: CleanuparrApi;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  let qbitClientId: string | undefined;
  let transmissionClientId: string | undefined;
  const ruleIds: string[] = [];

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    api = new CleanuparrApi({ token });
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await prepareQBit(qbit, QBIT_HOST);
    await transmission.ready();
    await transmission.clearAllTorrents();
    mkdirShared(TR_HOST);
  });

  test.beforeEach(async () => {
    await resetQBitWorkspace(qbit, QBIT_HOST);
  });

  test.afterEach(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => transmission.clearAllTorrents(),
      ...ruleIds.splice(0).map((id) => () => deleteRule(token, id)),
    ]);
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => transmission.clearAllTorrents(),
      ...ruleIds.map((id) => () => deleteRule(token, id)),
      () => deleteClient(token, qbitClientId),
      () => deleteClient(token, transmissionClientId),
      () => restoreDownloadCleaner(token, previousCleaner),
    ]);
  });

  test('cleans one torrent from each client in a single run', async () => {
    test.setTimeout(120_000);

    qbitClientId = await createCleanerQBitClient(token, qbit, 'qBittorrent multi client e2e');
    const qbitRule = await addSeedingRule(token, qbitClientId, {
      name: 'qbit multi client delete',
      categories: ['multi-qbit'],
      maxSeedTime: 0,
      action: 'Delete',
      deleteSourceFiles: false,
    });
    ruleIds.push(qbitRule);

    const trCreate = await createDownloadClient(token, {
      enabled: true,
      name: 'Transmission multi client e2e',
      typeName: transmission.typeName,
      host: transmission.cleanuparrHost,
      username: transmission.username,
      password: transmission.password,
    });
    expect(trCreate.status).toBeLessThan(300);
    transmissionClientId = (await trCreate.json()).id;
    const trRule = await addSeedingRule(token, transmissionClientId!, {
      name: 'transmission multi client delete',
      categories: [TR_SLUG],
      maxSeedTime: 0,
      action: 'Delete',
      deleteSourceFiles: false,
    });
    ruleIds.push(trRule);

    const qbitTorrent = await addSeedingTorrent(qbit, {
      hostSavePath: QBIT_HOST,
      clientSavePath: `/downloads/${QBIT_SLUG}`,
      name: 'multi-client-qbit',
      category: 'multi-qbit',
      announce: DEAD_ANNOUNCE,
    });

    const trFixture = buildFolderTorrent(TR_HOST, 'multi-client-transmission', 32_768, DEAD_ANNOUNCE);
    await transmission.addSeedingTorrent({
      metainfo: trFixture.metainfo,
      savePath: `/downloads/${TR_SLUG}`,
      category: TR_SLUG,
      infoHash: trFixture.infoHash,
    });
    await expect
      .poll(async () => (await transmission.getTorrentInfo(trFixture.infoHash)).status, {
        message: 'the Transmission torrent never started seeding',
        timeout: 30_000,
      })
      .toBe(6);

    await runJob(token, 'DownloadCleaner');

    await expect
      .poll(() => isTorrentPresent(qbit, qbitTorrent.infoHash), {
        message: 'the qBittorrent torrent was not cleaned',
        timeout: 30_000,
      })
      .toBe(false);
    await expect
      .poll(async () => (await transmission.listTorrents()).some((t) => t.hash.toLowerCase() === trFixture.infoHash.toLowerCase()), {
        message: 'the Transmission torrent was not cleaned',
        timeout: 30_000,
      })
      .toBe(false);
    await expect
      .poll(async () => (await eventsFor(api, 'DownloadCleaned', qbitTorrent.infoHash)).length, {
        message: 'the qBittorrent DownloadCleaned event was not recorded',
        timeout: 30_000,
      })
      .toBeGreaterThanOrEqual(1);
    await expect
      .poll(async () => (await eventsFor(api, 'DownloadCleaned', trFixture.infoHash)).length, {
        message: 'the Transmission DownloadCleaned event was not recorded',
        timeout: 30_000,
      })
      .toBeGreaterThanOrEqual(1);
  });

  test('continues with the next client when one fails to list torrents', async ({}, testInfo) => {
    test.setTimeout(120_000);

    let brokenClientId: string | undefined;
    let workingClientId: string | undefined;
    let brokenRuleId: string | undefined;
    let ruleId: string | undefined;

    try {
      await brokenClient.resetAll();
      await brokenClient.stubMany([
        DownloadClientStubs.qbitLoginOkStub(),
        DownloadClientStubs.qbitVersionStub(),
        {
          request: { method: 'GET', urlPath: '/api/v2/torrents/info' },
          response: { status: 500, body: 'broken' },
        },
      ]);

      const brokenRes = await createDownloadClient(token, {
        enabled: true,
        name: 'qBittorrent broken list multi client e2e',
        typeName: 'qBittorrent',
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'adminadmin',
      });
      expect(brokenRes.status).toBeLessThan(300);
      brokenClientId = (await brokenRes.json()).id;
      // A client without rules is never asked for its torrents.
      brokenRuleId = await addSeedingRule(token, brokenClientId!, {
        name: 'multi client failure broken',
        categories: ['multi-failure'],
        maxSeedTime: 0,
        action: 'Delete',
        deleteSourceFiles: false,
      });

      workingClientId = await createCleanerQBitClient(token, qbit, 'qBittorrent loop control e2e');
      ruleId = await addSeedingRule(token, workingClientId, {
        name: 'multi client failure control',
        categories: ['multi-failure'],
        maxSeedTime: 0,
        action: 'Delete',
        deleteSourceFiles: false,
      });

      const torrent = await addSeedingTorrent(qbit, {
        hostSavePath: QBIT_HOST,
        clientSavePath: `/downloads/${QBIT_SLUG}`,
        name: 'multi-client-failure-control',
        category: 'multi-failure',
        announce: DEAD_ANNOUNCE,
      });

      await runJob(token, 'DownloadCleaner');

      await expect
        .poll(() => isTorrentPresent(qbit, torrent.infoHash), {
          message: 'the reachable client was not processed after the failing client',
          timeout: 30_000,
        })
        .toBe(false);
      expect(
        await brokenClient.findRequests({ method: 'GET', urlPath: '/api/v2/torrents/info' }),
        'the failing client was never asked for its torrents',
      ).not.toHaveLength(0);
    } finally {
      await runCleanup(testInfo, [
        () => deleteRule(token, ruleId),
        () => deleteRule(token, brokenRuleId),
        () => deleteClient(token, workingClientId),
        () => deleteClient(token, brokenClientId),
        () => brokenClient.resetAll(),
      ]);
    }
  });
});
