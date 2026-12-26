import { test, expect, TEST_CONFIG, farFutureCron } from '../fixtures/base';
import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import type { Mapping, MockServers } from '../helpers/mocks';
import {
  cleanupQueueCheckEnvironment,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubArrQueue,
  uniqueHash,
} from '../helpers/queue-check';
import { appLogsSince } from '../helpers/test-lifecycle';

function delugeMethodStub(method: string, result: unknown, hash?: string): Mapping {
  const bodyPatterns: Array<Record<string, unknown>> = [
    { matchesJsonPath: `$[?(@.method == '${method}')]` },
  ];
  if (hash) {
    bodyPatterns.push({ matchesJsonPath: `$[?(@.params[0] == '${hash}')]` });
  }
  return {
    request: { method: 'POST', urlPath: '/json', bodyPatterns },
    response: { status: 200, jsonBody: { id: 1, result, error: null } },
  };
}

function delugeErrorStub(method: string, hash: string, message: string): Mapping {
  return {
    request: {
      method: 'POST',
      urlPath: '/json',
      bodyPatterns: [
        { matchesJsonPath: `$[?(@.method == '${method}')]` },
        { matchesJsonPath: `$[?(@.params[0] == '${hash}')]` },
      ],
    },
    response: { status: 200, jsonBody: { id: 1, result: null, error: { message, code: 2 } } },
  };
}

async function stubDelugeLogin(mocks: MockServers): Promise<void> {
  await mocks.downloadClient.stubMany([
    delugeMethodStub('auth.login', true),
    delugeMethodStub('web.connected', true),
  ]);
}

test.describe('Deluge regressions', () => {
  test('an empty password sends auth.login with an empty string', async ({ api, mocks }) => {
    await stubDelugeLogin(mocks);

    const res = await api.downloadClient.test(
      buildDownloadClientPayload('deluge', {
        name: 'deluge-empty-password',
        host: TEST_CONFIG.mocks.downloadClientUrl,
      }),
    );
    expect(res.status, await res.text()).toBe(200);

    const requests = await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/json' });
    const login = requests
      .map((request) => JSON.parse(request.body ?? '{}') as { method?: string; params?: unknown[] })
      .find((body) => body.method === 'auth.login');
    expect(login, 'Deluge was never asked to log in').toBeDefined();
    expect(login?.params).toEqual(['']);
  });

  test('unknown hash errors do not stop the run while the control torrent is processed', async ({ api, mocks }) => {
    const token = await loginAndGetToken();
    const admin = new CleanuparrApi({ token });
    const baseline = await admin.queueCleaner.getJsonConfig();
    const noneTypeHash = uniqueHash();
    const keyErrorHash = uniqueHash();
    const controlHash = uniqueHash();
    const startedAt = new Date().toISOString();

    try {
      const clientName = `deluge-hash-${Date.now()}`;
      await setupQueueCheckEnvironment(admin, {
        clientName,
        client: buildDownloadClientPayload('deluge', {
          name: clientName,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          password: 'deluge-password',
        }),
      });

      await mocks.downloadClient.stubMany([
        delugeMethodStub('auth.login', true),
        delugeMethodStub('web.connected', true),
        delugeErrorStub(
          'web.get_torrent_status',
          noneTypeHash,
          "'NoneType' object has no attribute 'call'",
        ),
        delugeErrorStub('web.get_torrent_status', keyErrorHash, `KeyError: '${keyErrorHash}'`),
        delugeMethodStub(
          'web.get_torrent_status',
          {
            hash: controlHash,
            state: 'Downloading',
            name: 'deluge-control',
            private: false,
            total_size: 1024,
            total_done: 512,
            is_finished: false,
            label: '',
            seeding_time: 0,
            ratio: 0,
            total_seeds: 0,
            trackers: [],
            download_payload_rate: 0,
            download_location: '/downloads',
            eta: -1,
          },
          controlHash,
        ),
        delugeMethodStub(
          'web.get_torrent_files',
          {
            contents: {
              'video.mkv': {
                type: 'file',
                index: 0,
                path: 'video.mkv',
                size: 1024,
                priority: 0,
              },
            },
            type: 'dir',
          },
          controlHash,
        ),
      ]);

      await stubArrQueue(mocks, [
        { id: 7901, title: 'unknown-hash-none-type', downloadId: noneTypeHash, seriesId: 1, episodeId: 1 },
        { id: 7902, title: 'unknown-hash-key-error', downloadId: keyErrorHash, seriesId: 1, episodeId: 2 },
        { id: 7903, title: 'deluge-control', downloadId: controlHash, seriesId: 1, episodeId: 3 },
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
        .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 7903), {
          message: 'the control torrent was never removed after the unknown hash errors',
          timeout: 30_000,
        })
        .toBe(true);

      const deletes = await queueDeletes(mocks.arr);
      expect(deletes.some((call) => call.id === 7901)).toBe(false);
      expect(deletes.some((call) => call.id === 7902)).toBe(false);

      await expect.poll(() => appLogsSince(startedAt), { timeout: 15_000 }).toContain('item marked for removal');
      expect(appLogsSince(startedAt), 'the unknown hash errors must be handled as not found').not.toContain(
        'Error checking download',
      );
    } finally {
      await admin.queueCleaner.updateConfig(baseline).catch(() => undefined);
      await cleanupQueueCheckEnvironment(admin);
    }
  });
});
