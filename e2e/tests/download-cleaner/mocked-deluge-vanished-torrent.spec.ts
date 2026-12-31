import { randomBytes } from 'node:crypto';
import { test, expect } from '@playwright/test';
import { loginAndGetToken, createDownloadClient, runJob } from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';
import {
  addSeedingRule,
  clearDownloadClients,
  deleteClient,
  deleteRule,
  enableDownloadCleaner,
  eventsFor,
  restoreDownloadCleaner,
  runCleanup,
  type CleanerConfigSnapshot,
} from '../helpers/download-cleaner';
import { WireMockClient, type Mapping } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';

function delugeMethodStub(method: string, result: unknown): Mapping {
  return {
    request: {
      method: 'POST',
      urlPath: '/json',
      bodyPatterns: [{ matchesJsonPath: `$[?(@.method == '${method}')]` }],
    },
    response: { status: 200, jsonBody: { id: 1, result, error: null } },
  };
}

function delugeDeleteStub(hash: string, result: unknown): Mapping {
  return {
    request: {
      method: 'POST',
      urlPath: '/json',
      bodyPatterns: [
        { matchesJsonPath: "$[?(@.method == 'core.remove_torrents')]" },
        { contains: hash },
      ],
    },
    response: { status: 200, jsonBody: { id: 1, result, error: null } },
  };
}

function delugeStatus(hash: string, label: string): Record<string, unknown> {
  return {
    hash,
    name: `torrent-${hash.slice(0, 6)}`,
    state: 'Seeding',
    is_finished: true,
    ratio: 0,
    seeding_time: 3600,
    label,
    trackers: [],
    total_seeds: 1,
    download_location: '/downloads',
  };
}

test.describe.serial('Download Cleaner with a vanished Deluge torrent', () => {
  const dlc = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);
  let token: string;
  let api: CleanuparrApi;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  let clientId: string | undefined;
  let ruleId: string | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    api = new CleanuparrApi({ token });
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await dlc.waitReady();
    await dlc.resetAll();
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => deleteRule(token, ruleId),
      () => deleteClient(token, clientId),
      () => dlc.resetAll(),
      () => restoreDownloadCleaner(token, previousCleaner),
    ]);
  });

  test('skips the vanished torrent and cleans the next one', async () => {
    test.setTimeout(120_000);
    ruleId = undefined;
    clientId = undefined;

    const vanishedHash = randomBytes(20).toString('hex');
    const liveHash = randomBytes(20).toString('hex');
    const category = `deluge-vanished-${Date.now()}`;

    await dlc.stubMany([
      delugeMethodStub('auth.login', true),
      delugeMethodStub('web.connected', true),
      delugeMethodStub('core.get_torrents_status', {
        [vanishedHash]: delugeStatus(vanishedHash, category),
        [liveHash]: delugeStatus(liveHash, category),
      }),
      delugeDeleteStub(vanishedHash, [[vanishedHash, `torrent_id ${vanishedHash} not in session.`]]),
      delugeDeleteStub(liveHash, []),
    ]);

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: `Deluge vanished ${Date.now()}`,
      typeName: 'Deluge',
      host: TEST_CONFIG.mocks.downloadClientUrl,
      password: 'deluge-password',
    });
    expect(createRes.status, await createRes.clone().text()).toBeLessThan(300);
    clientId = (await createRes.json()).id as string;
    ruleId = await addSeedingRule(token, clientId, {
      name: `deluge vanished ${Date.now()}`,
      categories: [category],
      maxRatio: 0,
      minSeedTime: 0,
      maxSeedTime: -1,
      action: 'Delete',
      deleteSourceFiles: false,
    });

    await runJob(token, 'DownloadCleaner');

    await expect
      .poll(async () => (await eventsFor(api, 'DownloadCleaned', liveHash)).length, {
        message: 'the live Deluge torrent was not recorded as cleaned',
        timeout: 60_000,
        intervals: [1_000],
      })
      .toBe(1);
    expect(
      await eventsFor(api, 'DownloadCleaned', vanishedHash),
      'the vanished Deluge torrent was recorded as cleaned',
    ).toHaveLength(0);
  });
});
