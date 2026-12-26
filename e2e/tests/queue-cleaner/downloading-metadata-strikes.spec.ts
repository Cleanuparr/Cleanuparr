import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken } from '../helpers/app-api';
import {
  deleteAllDownloadClients,
  deleteAllInstances,
  eventsFor,
  queueDeletes,
  waitForEventCount,
  stubArrQueue,
  uniqueHash,
} from '../helpers/queue-check';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { farFutureCron, test, expect, TEST_CONFIG } from '../fixtures/base';

const qbit = new QBittorrentDriver();

let baselineQc: Record<string, unknown>;
let admin: CleanuparrApi;

test.describe.serial('Queue Cleaner downloading metadata strikes', () => {
  test.beforeAll(async () => {
    admin = new CleanuparrApi({ token: await loginAndGetToken() });
    baselineQc = await admin.queueCleaner.getJsonConfig();

    await deleteAllDownloadClients(admin);
    await deleteAllInstances(admin, 'sonarr');
    await deleteAllInstances(admin, 'radarr');

    await qbit.ready();
    await qbit.clearAllTorrents();

    const client = await admin.downloadClient.create({
      enabled: true,
      name: `qbit-meta-${Date.now()}`,
      typeName: qbit.typeName,
      host: qbit.cleanuparrHost,
      username: qbit.username ?? '',
      password: qbit.password ?? '',
    });
    expect(client.status, await client.text()).toBeLessThan(300);

    const instance = await admin.arr.createInstance('sonarr', {
      name: `sonarr-meta-${Date.now()}`,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'k',
      version: 4,
      enabled: true,
    });
    expect(instance.status, await instance.text()).toBeLessThan(300);
  });

  test.afterEach(async () => {
    await admin.queueCleaner.updateConfig(baselineQc);
    await qbit.clearAllTorrents().catch(() => undefined);
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await deleteAllInstances(admin, 'sonarr');
    await deleteAllDownloadClients(admin);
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

    for (let run = 1; run <= 3; run++) {
      expect((await api.jobs.trigger('QueueCleaner')).status).toBeLessThan(300);

      await waitForEventCount(api, 'DownloadingMetadataStrike', hash, run);

      if (run < 3) {
        expect((await queueDeletes(mocks.arr)).some((call) => call.id === 4001)).toBe(false);
      }
    }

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
