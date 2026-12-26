import { join, resolve } from 'node:path';
import { rmSync } from 'node:fs';
import { CleanuparrApi } from '../helpers/api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import {
  cleanupQueueCheckEnvironment,
  eventsFor,
  setupQueueCheckEnvironment,
  stubArrQueue,
  waitForEventCount,
} from '../helpers/queue-check';
import { DEAD_ANNOUNCE } from '../helpers/download-cleaner';
import { buildFolderTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { TransmissionDriver } from '../helpers/torrent-clients/transmission';
import { farFutureCron, test, expect } from '../fixtures/base';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const transmission = new TransmissionDriver();

let baselineQc: Record<string, unknown>;
let token: string;
let admin: CleanuparrApi;
let ruleId: string | undefined;
let hostDir: string | undefined;

test.describe.serial('Queue Cleaner Transmission stalled download with unknown ETA', () => {
  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();
    await transmission.ready();
    await transmission.clearAllTorrents();

    const id = Date.now().toString(36);
    hostDir = join(HOST_DOWNLOADS, 'transmission', `stall-${id}`);
    resetDirectory(hostDir);
    mkdirShared(HOST_DOWNLOADS);

    const clientName = `transmission-stall-${id}`;
    await setupQueueCheckEnvironment(admin, {
      clientName,
      client: buildDownloadClientPayload('transmission', {
        name: clientName,
        host: transmission.cleanuparrHost,
        username: transmission.username,
        password: transmission.password,
      }),
    });

    const res = await admin.queueCleaner.updateConfig({
      ...baselineQc,
      cronExpression: farFutureCron(),
      useAdvancedScheduling: true,
      ignoredDownloads: [],
      downloadingMetadataMaxStrikes: 0,
      failedImport: { ...(baselineQc.failedImport as Record<string, unknown>), maxStrikes: 0 },
    });
    expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
    await transmission.clearAllTorrents().catch(() => undefined);
    if (hostDir) {
      rmSync(hostDir, { recursive: true, force: true });
    }
  });

  test.afterEach(async () => {
    if (ruleId) {
      await admin.queueCleaner.deleteRule('stall', ruleId);
      ruleId = undefined;
    }
  });

  test('strikes an incomplete Transmission download reporting eta -1 and zero speed', async ({ mocks }) => {
    const id = Date.now().toString(36);
    const slug = hostDir!.split('/').pop()!;
    const name = `stall-no-peers-${id}`;
    const fx = buildFolderTorrent(hostDir!, name, 32_768, DEAD_ANNOUNCE);
    rmSync(fx.contentPath, { recursive: true, force: true });

    await transmission.addSeedingTorrent({
      metainfo: fx.metainfo,
      savePath: `/downloads/${slug}`,
      category: slug,
      infoHash: fx.infoHash,
    });
    await expect
      .poll(
        async () => {
          const info = await transmission.getTorrentInfo(fx.infoHash);
          return info.status === 4 && (info.rateDownload ?? 1) <= 0 && (info.eta ?? 0) < 0;
        },
        { message: 'Transmission never reported a downloading torrent with unknown ETA', timeout: 30_000, intervals: [500] },
      )
      .toBe(true);
    const info = await transmission.getTorrentInfo(fx.infoHash);
    expect(info.eta, 'the fixture must have the unknown-ETA value').toBeLessThan(0);

    const createRes = await admin.queueCleaner.createRule('stall', {
      name: `transmission-stall-rule-${id}`,
      enabled: true,
      maxStrikes: 3,
      privacyType: 'Both',
      contentType: 'All',
      minCompletionPercentage: 0,
      maxCompletionPercentage: 100,
      deletePrivateTorrentsFromClient: false,
      changeCategory: false,
      resetStrikesOnProgress: false,
      minimumProgress: null,
    });
    const body = await createRes.text();
    expect(createRes.status, body).toBeLessThan(300);
    ruleId = (JSON.parse(body) as { id: string }).id;

    await stubArrQueue(mocks, [
      { id: 3201, title: name, downloadId: fx.infoHash, seriesId: 4, episodeId: 41 },
    ]);
    await runJob(token, 'QueueCleaner');
    await waitForEventCount(admin, 'StalledStrike', fx.infoHash, 1);
    const strikes = await eventsFor(admin, 'StalledStrike', fx.infoHash);
    expect(strikes[0].strikeCount).toBe(1);
  });

  test.afterEach(async () => {
    if (ruleId) {
      await admin.queueCleaner.deleteRule('stall', ruleId);
      ruleId = undefined;
    }
  });
});
