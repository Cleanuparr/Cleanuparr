import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import {
  queueDeletes,
  setupQueueCheckEnvironment,
  cleanupQueueCheckEnvironment,
  stubArrQueue,
  uniqueHash,
} from '../helpers/queue-check';
import { farFutureCron } from '../fixtures/base';

test.describe('uTorrent response parsing regression', () => {
  test('quoted numbers and decimal values in the torrent and file lists are parsed', async ({ mocks }) => {
    const token = await loginAndGetToken();
    const admin = new CleanuparrApi({ token });
    const baseline = await admin.queueCleaner.getJsonConfig();
    const hash = uniqueHash();
    const tokenValue = 'utorrent-token';
    const guid = 'test-guid';

    try {
      const clientName = `utorrent-parse-${Date.now()}`;
      await setupQueueCheckEnvironment(admin, {
        clientName,
        client: buildDownloadClientPayload('utorrent', {
          name: clientName,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          username: 'admin',
          password: 'admin',
        }),
      });

      const rowFields = [
        `"${hash}"`,
        '"137"',
        '"utorrent-quoted"',
        '1024000.0',
        '"500"',
        '1024000.0',
        '"0"',
        '"0"',
        '"0"',
        '"1024"',
        '"-1"',
        '"7"',
        '"5"',
        '"50"',
        '"5"',
        '"50"',
        '"1"',
        '"0"',
        '0.0',
        'null',
        'null',
        'null',
        'null',
        '"1700000000"',
        '"0"',
        '""',
        '"/downloads"',
      ];
      expect(rowFields).toHaveLength(27);

      const listBody = `{"build":45816,"torrents":[[${rowFields.join(',')}]],"label":[]}`;
      const filesBody = `{"files":["${hash}",[["video.mkv","1000",1000.0,"0"]]]}`;
      const propertiesBody = JSON.stringify({
        props: [
          {
            hash,
            trackers: '',
            uploadlimit: -1,
            downloadlimit: -1,
            pex: 0,
            dht: 1,
            seedratio: 1000,
          },
        ],
      });

      await mocks.downloadClient.stubMany([
        {
          request: { method: 'GET', urlPath: '/gui/token.html' },
          response: {
            status: 200,
            body: `<html><div id='token' style='display:none;'>${tokenValue}</div></html>`,
            headers: { 'Content-Type': 'text/html', 'Set-Cookie': `GUID=${guid}; Path=/` },
          },
        },
        {
          request: {
            method: 'GET',
            urlPath: '/gui/',
            queryParameters: { list: { equalTo: '1' } },
          },
          response: {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
            body: listBody,
          },
        },
        {
          request: {
            method: 'GET',
            urlPath: '/gui/',
            queryParameters: {
              action: { equalTo: 'getfiles' },
              hash: { equalTo: hash },
            },
          },
          response: {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
            body: filesBody,
          },
        },
        {
          request: {
            method: 'GET',
            urlPath: '/gui/',
            queryParameters: {
              action: { equalTo: 'getprops' },
              hash: { equalTo: hash },
            },
          },
          response: {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
            body: propertiesBody,
          },
        },
      ]);

      await stubArrQueue(mocks, [
        { id: 7801, title: 'utorrent-quoted', downloadId: hash, seriesId: 1, episodeId: 1 },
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
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7801), {
          message: 'the uTorrent download was never removed',
          timeout: 30_000,
        })
        .toBe(true);
    } finally {
      await admin.queueCleaner.updateConfig(baseline).catch(() => undefined);
      await cleanupQueueCheckEnvironment(admin);
    }
  });
});
