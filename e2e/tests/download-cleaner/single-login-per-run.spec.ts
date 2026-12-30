import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import {
  clearDownloadClients,
  deleteClient,
  enableDownloadCleaner,
  restoreDownloadCleaner,
  type CleanerConfigSnapshot,
} from '../helpers/download-cleaner';
import { DownloadClientStubs } from '../helpers/mocks';
import { test, expect, TEST_CONFIG } from '../fixtures/base';

let token: string;
let admin: CleanuparrApi;

test.describe.serial('Download Cleaner single login per run', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
  });

  test('one download client logs in once for the whole run', async ({ mocks }) => {
    test.setTimeout(120_000);
    let previousCleaner: CleanerConfigSnapshot | undefined;
    let clientId: string | undefined;

    try {
      await clearDownloadClients(token);
      previousCleaner = await enableDownloadCleaner(token);

      const create = await admin.downloadClient.create(
        buildDownloadClientPayload('qbittorrent', {
          name: `qbit-dc-login-${Date.now()}`,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          username: 'admin',
          password: 'admin',
        }),
      );
      const createBody = await create.text();
      expect(create.status, createBody).toBeLessThan(300);
      clientId = JSON.parse(createBody).id as string;

      await mocks.downloadClient.stubMany([
        DownloadClientStubs.qbitLoginOkStub(),
        DownloadClientStubs.qbitTorrentsStub([]),
      ]);
      await mocks.downloadClient.resetRequests();

      await runJob(token, 'DownloadCleaner');

      const loginRequests = await mocks.downloadClient.findRequests({
        method: 'POST',
        urlPath: '/api/v2/auth/login',
      });
      expect(loginRequests, 'the download client must log in once for the whole run').toHaveLength(1);
    } finally {
      await deleteClient(token, clientId).catch(() => undefined);
      await restoreDownloadCleaner(token, previousCleaner).catch(() => undefined);
      await clearDownloadClients(token).catch(() => undefined);
    }
  });
});
