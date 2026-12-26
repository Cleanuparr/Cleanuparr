import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import {
  cleanupQueueCheckEnvironment,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubArrQueue,
  uniqueHash,
  waitForEventCount,
} from '../helpers/queue-check';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { farFutureCron, test, expect } from '../fixtures/base';

const qbit = new QBittorrentDriver();

let baselineQc: Record<string, unknown>;
let token: string;
let admin: CleanuparrApi;

test.describe.serial('Queue Cleaner downloading metadata strikes', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();

    const clientName = `qbit-meta-${Date.now()}`;
    await qbit.ready();
    await qbit.clearAllTorrents();
    await setupQueueCheckEnvironment(admin, {
      clientName,
      client: {
        enabled: true,
        name: clientName,
        typeName: qbit.typeName,
        host: qbit.cleanuparrHost,
        username: qbit.username ?? '',
        password: qbit.password ?? '',
      },
    });
  });

  test.afterEach(async () => {
    await admin.queueCleaner.updateConfig(baselineQc);
    await qbit.clearAllTorrents().catch(() => undefined);
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
    await qbit.clearAllTorrents().catch(() => undefined);
  });

  test('a magnet without metadata is struck and removed at the limit', async ({ api, mocks }) => {
    const hash = uniqueHash();
    const title = `magnet-no-metadata-${Date.now().toString(36)}`;
    const magnetUri = `magnet:?xt=urn:btih:${hash}&dn=${encodeURIComponent(title)}`;

    await qbit.addMagnet({ magnetUri, savePath: '/downloads', category: '' });
    await expect
      .poll(() => qbit.getState(hash), {
        message: 'qBittorrent never reported the magnet as fetching metadata',
        timeout: 30_000,
      })
      .toMatch(/^(forced)?metaDL$/);

    await stubArrQueue(mocks, [
      { id: 4001, title, downloadId: hash, seriesId: 5, episodeId: 51 },
    ]);

    const res = await api.queueCleaner.updateConfig({
      ...baselineQc,
      cronExpression: farFutureCron(),
      useAdvancedScheduling: true,
      ignoredDownloads: [],
      downloadingMetadataMaxStrikes: 3,
      failedImport: { ...(baselineQc.failedImport as Record<string, unknown>), maxStrikes: 0 },
    });
    expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);

    for (let run = 0; run < 2; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'DownloadingMetadataStrike', hash, 2);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 4001)).toBe(false);

    await runJob(token, 'QueueCleaner');
    await waitForEventCount(api, 'DownloadingMetadataStrike', hash, 3);

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 4001), {
        message: 'the metadata download was never removed at the strike limit',
        timeout: 30_000,
      })
      .toBe(true);

    const removed = (await queueDeletes(mocks.arr)).find((call) => call.id === 4001);
    expect(removed?.removeFromClient).toBe(true);
    expect(removed?.blocklist).toBe(true);
  });
});
