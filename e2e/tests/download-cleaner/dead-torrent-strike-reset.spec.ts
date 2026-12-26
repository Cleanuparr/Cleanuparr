import { test, expect } from '@playwright/test';
import { join } from 'node:path';
import { loginAndGetToken, runJob, updateDeadTorrentConfig } from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';
import {
  CleanerConfigSnapshot,
  DEAD_ANNOUNCE,
  HOST_DOWNLOADS,
  addSeedingTorrent,
  clearDownloadClients,
  countEvents,
  createCleanerQBitClient,
  deleteClient,
  enableDownloadCleaner,
  prepareQBit,
  resetQBitWorkspace,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { WireMockClient } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';

const SLUG = 'qbittorrent-strike-reset';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const CATEGORY = 'strike-reset';
const TARGET_CATEGORY = 'cleanuparr-dead';
const MAX_STRIKES = 3;
const TRACKER_ANNOUNCE = 'http://127.0.0.1:9200/announce';

const qbit = new QBittorrentDriver();

function announceBody(complete: number): string {
  return `d8:completei${complete}e10:incompletei0e8:intervali60e5:peers0:e`;
}

test.describe.serial('Dead torrent strike reset', () => {
  let token: string;
  let api: CleanuparrApi;
  let clientId: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  const dlc = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();
    api = new CleanuparrApi({ token });

    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await dlc.resetMappings();
    await prepareQBit(qbit, HOST_SLUG);
    clientId = await createCleanerQBitClient(token, qbit, 'qBittorrent strike reset e2e');
  });

  test.beforeEach(async () => {
    await resetQBitWorkspace(qbit, HOST_SLUG);
  });

  test.afterEach(async (_args, testInfo) => {
    await runCleanup(testInfo, [() => qbit.clearAllTorrents()]);
  });

  test.afterAll(async (_args, testInfo) => {
    await runCleanup(testInfo, [
      () => qbit.clearAllTorrents(),
      () => api.general.purgeStrikes(),
      () => dlc.resetMappings(),
      () => deleteClient(token, clientId),
      () => restoreDownloadCleaner(token, previousCleaner),
    ]);
  });

  async function addSeeding(name: string, announce: string) {
    return addSeedingTorrent(qbit, {
      hostSavePath: HOST_SLUG,
      clientSavePath: CLIENT_SAVE_PATH,
      name,
      category: CATEGORY,
      announce,
    });
  }

  async function stubAnnounce(complete: number): Promise<string> {
    const stub = await dlc.stub({
      request: { method: 'GET', urlPath: '/announce' },
      response: {
        status: 200,
        headers: { 'Content-Type': 'text/plain' },
        body: announceBody(complete),
      },
    });
    return stub.id;
  }

  async function removeStub(id: string): Promise<void> {
    const res = await fetch(`${TEST_CONFIG.mocks.downloadClientAdminUrl}/mappings/${id}`, {
      method: 'DELETE',
    });
    expect(res.ok, `remove WireMock stub: ${res.status}`).toBe(true);
  }

  async function reannounceQbittorrent(infoHash: string): Promise<void> {
    const loginRes = await fetch('http://localhost:8090/api/v2/auth/login', {
      method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
      body: new URLSearchParams({ username: 'admin', password: 'adminadmin' }).toString(),
    });
    expect(loginRes.ok, `qBittorrent login: ${loginRes.status}`).toBe(true);
    const cookie = (loginRes.headers.get('set-cookie') ?? '').split(';')[0];
    const res = await fetch('http://localhost:8090/api/v2/torrents/reannounce', {
      method: 'POST',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded',
        ...(cookie ? { Cookie: cookie } : {}),
      },
      body: new URLSearchParams({ hashes: infoHash }).toString(),
    });
    expect(res.ok, `qBittorrent reannounce: ${res.status}`).toBe(true);
  }

  test('resets strikes when seeders return while an unrecovered dead torrent keeps striking', async () => {
    test.setTimeout(120_000);

    const deadRes = await updateDeadTorrentConfig(token, clientId, {
      enabled: true,
      targetCategory: TARGET_CATEGORY,
      useTag: false,
      ignoreSeeders: false,
      maxStrikes: MAX_STRIKES,
      categories: [CATEGORY],
    });
    expect(deadRes.status, `updateDeadTorrentConfig: ${deadRes.status}`).toBe(200);
    await api.general.purgeStrikes();

    let stubId = await stubAnnounce(0);
    const target = await addSeeding('strike-reset-target', TRACKER_ANNOUNCE);
    const control = await addSeeding('strike-reset-control', DEAD_ANNOUNCE);

    await qbit.forceStart(target.infoHash);
    await qbit.forceStart(control.infoHash);

    await expect
      .poll(
        async () => {
          const statuses = await qbit.getTrackerStatuses(target.infoHash);
          const working = statuses.some((t) => t.url === TRACKER_ANNOUNCE && t.status === 2);
          return working && (await qbit.getSwarmSeeds(target.infoHash)) === 0;
        },
        { message: 'the target tracker never reported zero seeders', timeout: 30_000, intervals: [500] },
      )
      .toBe(true);

    const targetBaseline = await countEvents(api, 'DeadTorrentStrike', target.infoHash);
    const controlBaseline = await countEvents(api, 'DeadTorrentStrike', control.infoHash);
    const resetBaseline = await countEvents(api, 'StrikeReset', target.infoHash);

    await runJob(token, 'DownloadCleaner');

    expect(await countEvents(api, 'DeadTorrentStrike', target.infoHash), 'the target was not struck').toBe(
      targetBaseline + 1,
    );
    expect(await countEvents(api, 'DeadTorrentStrike', control.infoHash), 'the control was not struck').toBe(
      controlBaseline + 1,
    );

    await removeStub(stubId);
    stubId = await stubAnnounce(5);
    await reannounceQbittorrent(target.infoHash);
    await expect
      .poll(async () => (await qbit.getSwarmSeeds(target.infoHash)) ?? 0, {
        message: 'the target torrent never reported the returned seeders',
        timeout: 30_000,
        intervals: [500],
      })
      .toBeGreaterThanOrEqual(5);

    await runJob(token, 'DownloadCleaner');

    expect(await countEvents(api, 'DeadTorrentStrike', control.infoHash), 'the control was not struck again').toBe(
      controlBaseline + 2,
    );
    expect(await countEvents(api, 'StrikeReset', target.infoHash), 'the recovered torrent strikes were not reset').toBe(
      resetBaseline + 1,
    );
    expect(await countEvents(api, 'DeadTorrentStrike', target.infoHash), 'the recovered torrent was struck again').toBe(
      targetBaseline + 1,
    );
    expect(await qbit.getTorrentCategory(target.infoHash), 'the recovered torrent was moved').toBe(CATEGORY);
    expect(await qbit.getTorrentCategory(control.infoHash), 'the unrecovered torrent was moved before the limit').toBe(
      CATEGORY,
    );

    if (stubId) {
      await removeStub(stubId);
    }
  });
});
