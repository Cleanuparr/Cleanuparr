import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { DownloadClientStubs } from '../helpers/mocks';
import {
  cleanupQueueCheckEnvironment,
  configureQuietQueueCleaner,
  setupQueueCheckEnvironment,
  stubArrQueue,
} from '../helpers/queue-check';
import { test, expect, TEST_CONFIG } from '../fixtures/base';

let token: string;
let admin: CleanuparrApi;

test.describe.serial('Queue Cleaner login reuse across arr instances', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
  });

  test('one login covers every enabled arr instance in a run', async ({ mocks }) => {
    test.setTimeout(120_000);
    const baselineQc = await admin.queueCleaner.getJsonConfig();
    const clientName = `qbit-login-reuse-${Date.now()}`;

    try {
      await setupQueueCheckEnvironment(admin, {
        clientName,
        client: buildDownloadClientPayload('qbittorrent', {
          name: clientName,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          username: 'admin',
          password: 'admin',
        }),
        instances: [
          { type: 'sonarr', name: 'sonarr-login-one', url: TEST_CONFIG.mocks.arrUrl },
          { type: 'sonarr', name: 'sonarr-login-two', url: TEST_CONFIG.mocks.arrUrl },
          { type: 'sonarr', name: 'sonarr-login-three', url: TEST_CONFIG.mocks.arrUrl },
        ],
      });
      await configureQuietQueueCleaner(admin);

      await mocks.downloadClient.stub(DownloadClientStubs.qbitLoginOkStub());
      await stubArrQueue(mocks, []);
      await mocks.arr.resetRequests();
      await mocks.downloadClient.resetRequests();

      await runJob(token, 'QueueCleaner');

      const queueRequests = await mocks.arr.findRequests({ method: 'GET', urlPath: '/api/v3/queue' });
      expect(queueRequests, 'every enabled arr instance must be processed').toHaveLength(3);

      const loginRequests = await mocks.downloadClient.findRequests({
        method: 'POST',
        urlPath: '/api/v2/auth/login',
      });
      expect(loginRequests, 'the download client must log in once for the whole run').toHaveLength(1);
    } finally {
      await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
      await cleanupQueueCheckEnvironment(admin).catch(() => undefined);
    }
  });
});
