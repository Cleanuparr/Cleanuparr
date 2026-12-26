import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import type { Mapping } from '../helpers/mocks/wiremock-client';
import {
  cleanupQueueCheckEnvironment,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubArrQueue,
  uniqueHash,
} from '../helpers/queue-check';
import { farFutureCron } from '../fixtures/base';

const SESSION_ID = 'transmission-float-session';

function rpcStubs(methodBodies: Array<{ method: string; body: string }>): Mapping[] {
  const stubs: Mapping[] = methodBodies.map(({ method, body }) => ({
    request: {
      method: 'POST',
      urlPath: '/transmission/rpc',
      headers: { 'X-Transmission-Session-Id': { equalTo: SESSION_ID } },
      bodyPatterns: [{ matchesJsonPath: `$[?(@.method == '${method}')]` }],
    },
    response: {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
      body,
    },
    priority: 1,
  }));
  stubs.push({
    request: { method: 'POST', urlPath: '/transmission/rpc' },
    response: { status: 409, headers: { 'X-Transmission-Session-Id': SESSION_ID } },
    priority: 10,
  });
  return stubs;
}

test.describe('Transmission float limit regressions', () => {
  test('session-get float speed limits parse during test connection', async ({ api, mocks }) => {
    const sessionBody =
      '{"result":"success","arguments":{"speed-limit-down":100.0,"speed-limit-up":100.0,' +
      '"seedRatioLimit":2.0,"download-dir":"/downloads","rpc-version":18,"version":"4.1.0-beta.2"}}';
    await mocks.downloadClient.stubMany(rpcStubs([{ method: 'session-get', body: sessionBody }]));

    const res = await api.downloadClient.test(
      buildDownloadClientPayload('transmission', {
        name: 'transmission-float-test',
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'user',
        password: 'pass',
        urlBase: 'transmission',
      }),
    );
    expect(res.status, await res.text()).toBe(200);
  });

  test('torrent-get float integer fields parse during a cleanup run', async ({ mocks }) => {
    const token = await loginAndGetToken();
    const admin = new CleanuparrApi({ token });
    const baseline = await admin.queueCleaner.getJsonConfig();
    const hash = uniqueHash();

    try {
      const clientName = `transmission-float-${Date.now()}`;
      await setupQueueCheckEnvironment(admin, {
        clientName,
        client: buildDownloadClientPayload('transmission', {
          name: clientName,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          username: 'user',
          password: 'pass',
          urlBase: 'transmission',
        }),
      });

      const sessionBody =
        '{"result":"success","arguments":{"speed-limit-down":100.0,"speed-limit-up":100.0}}';
      const torrentBody =
        `{"result":"success","arguments":{"torrents":[{` +
        `"id":7.0,"hashString":"${hash}","name":"transmission-float","status":6,` +
        `"totalSize":2048.0,"downloadedEver":2048.0,"downloadDir":"/downloads",` +
        `"secondsSeeding":0.0,"uploadRatio":0.5,"rateDownload":0.0,"eta":-1.0,` +
        `"error":0.0,"errorString":"","isPrivate":false,"isFinished":false,` +
        `"addedDate":1700000000.0,"files":[{"name":"video.mkv","length":2048.0,"bytesCompleted":2048.0}],` +
        `"fileStats":[{"bytesCompleted":2048.0,"wanted":false,"priority":0.0}],` +
        `"trackers":[],"trackerStats":[],"labels":[]}]}}`;
      await mocks.downloadClient.stubMany(
        rpcStubs([
          { method: 'session-get', body: sessionBody },
          { method: 'torrent-get', body: torrentBody },
        ]),
      );

      await stubArrQueue(mocks, [
        { id: 7901, title: 'transmission-float', downloadId: hash, seriesId: 1, episodeId: 1 },
      ]);

      const config = await admin.queueCleaner.updateConfig({
        ...baseline,
        cronExpression: farFutureCron(),
        useAdvancedScheduling: true,
        ignoredDownloads: [],
        processNoContentId: false,
        downloadingMetadataMaxStrikes: 0,
        errored: { ...(baseline.errored as Record<string, unknown>), maxStrikes: 0 },
        failedImport: { ...(baseline.failedImport as Record<string, unknown>), maxStrikes: 0 },
      });
      expect(config.ok, `queue cleaner config update: ${config.status} ${await config.text()}`).toBe(true);

      await runJob(token, 'QueueCleaner');

      await expect
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7901), {
          message: 'the Transmission download was never removed',
          timeout: 30_000,
        })
        .toBe(true);
    } finally {
      await admin.queueCleaner.updateConfig(baseline).catch(() => undefined);
      await cleanupQueueCheckEnvironment(admin);
    }
  });
});
