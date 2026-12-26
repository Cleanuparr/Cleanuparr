import { test, expect } from '@playwright/test';
import { join, resolve } from 'node:path';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  updateDownloadCleanerConfig,
  getDownloadCleanerConfig,
  updateDeadTorrentConfig,
  triggerJob,
} from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { buildFolderTorrent, GeneratedTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { WireMockClient } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';
import { farFutureCron } from '../helpers/test-config';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const SLUG = 'qbittorrent-strike-reset';
const HOST_SLUG = join(HOST_DOWNLOADS, 'qbittorrent', SLUG);
const CLIENT_SAVE_PATH = `/downloads/${SLUG}`;
const CATEGORY = 'strike-reset';
const TARGET_CATEGORY = 'cleanuparr-dead';
const MAX_STRIKES = 3;
const TRACKER_ANNOUNCE = 'http://127.0.0.1:9200/announce';
const DEAD_ANNOUNCE = 'http://tracker.invalid/announce';

const qbit = new QBittorrentDriver();

interface CleanerConfigSnapshot {
  enabled: boolean;
  cronExpression: string;
  useAdvancedScheduling: boolean;
  ignoredDownloads: string[];
}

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

    for (const client of await listDownloadClients(token)) {
      await deleteDownloadClient(token, client.id);
    }

    const current = await (await getDownloadCleanerConfig(token)).json();
    previousCleaner = {
      enabled: current.enabled,
      cronExpression: current.cronExpression || '0 0 * * * ?',
      useAdvancedScheduling: current.useAdvancedScheduling ?? false,
      ignoredDownloads: current.ignoredDownloads ?? [],
    };
    await updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: farFutureCron(),
      useAdvancedScheduling: true,
      ignoredDownloads: [],
    });

    await dlc.resetMappings();
    mkdirShared(HOST_SLUG);
    await qbit.ready();
    await qbit.clearAllTorrents();

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent strike reset e2e',
      typeName: qbit.typeName,
      host: qbit.cleanuparrHost,
      username: qbit.username ?? '',
      password: qbit.password ?? '',
    });
    expect(createRes.status).toBeGreaterThanOrEqual(200);
    expect(createRes.status).toBeLessThan(300);
    clientId = (await createRes.json()).id;
  });

  test.beforeEach(async () => {
    await qbit.clearAllTorrents();
    resetDirectory(HOST_SLUG);
    mkdirShared(HOST_SLUG);
  });

  test.afterEach(async () => {
    await qbit.clearAllTorrents().catch(() => {});
  });

  test.afterAll(async () => {
    await qbit.clearAllTorrents().catch(() => {});
    await api.general.purgeStrikes().catch(() => {});
    await dlc.resetMappings().catch(() => {});
    if (clientId) {
      await deleteDownloadClient(token, clientId).catch(() => {});
    }
    if (previousCleaner) {
      await updateDownloadCleanerConfig(token, {
        enabled: previousCleaner.enabled,
        cronExpression: previousCleaner.cronExpression,
        useAdvancedScheduling: previousCleaner.useAdvancedScheduling,
        ignoredDownloads: previousCleaner.ignoredDownloads,
      }).catch(() => {});
    }
  });

  async function addSeeding(name: string, announce: string): Promise<GeneratedTorrent> {
    const fx = buildFolderTorrent(HOST_SLUG, name, 32_768, announce);
    await qbit.addSeedingTorrent({
      metainfo: fx.metainfo,
      savePath: CLIENT_SAVE_PATH,
      category: CATEGORY,
      infoHash: fx.infoHash,
    });
    await expect
      .poll(() => qbit.getState(fx.infoHash), {
        message: `${name} never started seeding`,
        timeout: 30_000,
        intervals: [500],
      })
      .toMatch(/^(uploading|stalledUP|forcedUP)$/);
    return fx;
  }

  async function countEvents(eventType: string, infoHash: string): Promise<number> {
    const res = await api.events.list({ eventType, page: 1, pageSize: 500 });
    expect(res.status, 'events query failed').toBe(200);
    const body = (await res.json()) as { items?: Array<{ itemHash?: string }> };
    const want = infoHash.toLowerCase();
    return (body.items ?? []).filter((e) => (e.itemHash ?? '').toLowerCase() === want).length;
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

    const targetBaseline = await countEvents('DeadTorrentStrike', target.infoHash);
    const controlBaseline = await countEvents('DeadTorrentStrike', control.infoHash);
    const resetBaseline = await countEvents('StrikeReset', target.infoHash);

    const trig1 = await triggerJob(token, 'DownloadCleaner');
    expect(trig1.ok, `triggerJob: ${trig1.status}`).toBe(true);
    await expect
      .poll(
        async () => ({
          target: await countEvents('DeadTorrentStrike', target.infoHash),
          control: await countEvents('DeadTorrentStrike', control.infoHash),
        }),
        { message: 'the first cleanup cycle did not strike both dead torrents', timeout: 45_000, intervals: [500] },
      )
      .toEqual({ target: targetBaseline + 1, control: controlBaseline + 1 });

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

    const trig2 = await triggerJob(token, 'DownloadCleaner');
    expect(trig2.ok, `triggerJob: ${trig2.status}`).toBe(true);
    await expect
      .poll(
        async () => ({
          control: await countEvents('DeadTorrentStrike', control.infoHash),
          reset: await countEvents('StrikeReset', target.infoHash),
        }),
        { message: 'the second cycle did not reset the recovered torrent strikes', timeout: 45_000, intervals: [500] },
      )
      .toEqual({
        control: controlBaseline + 2,
        reset: resetBaseline + 1,
      });

    expect(await countEvents('DeadTorrentStrike', target.infoHash), 'the recovered torrent was struck again').toBe(
      targetBaseline + 1,
    );
    expect(await qbit.getTorrentCategory(target.infoHash), 'the recovered torrent was moved').toBe(CATEGORY);
    expect(await qbit.getTorrentCategory(control.infoHash), 'the unrecovered torrent was moved before the limit').toBe(
      CATEGORY,
    );

    if (stubId) {
      await removeStub(stubId).catch(() => {});
    }
  });
});
