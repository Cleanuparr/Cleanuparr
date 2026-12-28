import { test, expect } from '@playwright/test';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  getDownloadCleanerConfig,
  updateDownloadCleanerConfig,
  createSeedingRule,
  deleteSeedingRule,
  runJob,
} from '../helpers/app-api';
import { WireMockClient } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';

const BAD_HASH = 'a'.repeat(32);
const NORMAL_HASH = 'b'.repeat(32);

function rulePayload(): Record<string, unknown> {
  return {
    name: `impossible-date-rule-${Date.now()}`,
    categories: ['incoming'],
    trackerPatterns: [],
    tagsAny: [],
    tagsAll: [],
    privacyType: 'Both',
    maxRatio: -1,
    minSeedTime: 0,
    maxSeedTime: 1,
    minSeeders: 0,
    maxInactiveDays: -1,
    action: 'Delete',
    deleteSourceFiles: true,
  };
}

function sharedFile(hash: string, name: string, sharedSince: number, lastUpload: number | null): Record<string, unknown> {
  return {
    hash,
    name,
    size_bytes: 32_768,
    incomplete: false,
    uploaded_bytes_total: 0,
    shared_since_at: sharedSince,
    last_upload_at: lastUpload,
    ecid: 4242,
    directory: '/downloads/incoming',
  };
}

test.describe.serial('aMule seeding rules with an impossible date', () => {
  const dlc = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);
  let token: string;
  let originalCleaner: Record<string, unknown>;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    originalCleaner = await (await getDownloadCleanerConfig(token)).json();
    await updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: '0 0 0 1 1 ?',
      useAdvancedScheduling: true,
      ignoredDownloads: [],
    });
    await dlc.waitReady();
    await dlc.resetAll();
    for (const client of await listDownloadClients(token)) {
      await deleteDownloadClient(token, client.id);
    }
  });

  test.afterEach(async () => {
    await dlc.resetAll().catch(() => undefined);
  });

  test.afterAll(async () => {
    await dlc.resetAll().catch(() => undefined);
    await updateDownloadCleanerConfig(token, originalCleaner).catch(() => undefined);
  });

  test('keeps the torrent with an impossible date and deletes the normal one', async () => {
    test.setTimeout(120_000);
    const now = Math.floor(Date.now() / 1000);
    const milliseconds = now * 1000;
    const bad = sharedFile(BAD_HASH, 'bad-date.epub', milliseconds, milliseconds);
    const normal = sharedFile(NORMAL_HASH, 'normal.epub', now - 7200, null);

    await dlc.stubMany([
      {
        request: { method: 'GET', urlPath: '/api/v1/health' },
        response: { status: 200, jsonBody: { status: 'ok', ec_connected: true, snapshot_ready: true } },
      },
      {
        request: { method: 'GET', urlPath: '/api/v1/version' },
        response: { status: 200, jsonBody: { amuleapi_version: '3.2.0' } },
      },
      {
        request: { method: 'POST', urlPath: '/api/v1/auth/login' },
        response: {
          status: 200,
          jsonBody: { token: 'amule-test-token', role: 'admin', expires_at: now + 86_400, session_id: 'e2e' },
        },
      },
      {
        request: { method: 'GET', urlPath: '/api/v1/shared' },
        response: { status: 200, jsonBody: { shared: [bad, normal], total: 2 } },
      },
      {
        request: { method: 'GET', urlPath: `/api/v1/shared/${BAD_HASH}` },
        response: { status: 200, jsonBody: bad },
      },
      {
        request: { method: 'GET', urlPath: `/api/v1/shared/${NORMAL_HASH}` },
        response: { status: 200, jsonBody: normal },
      },
      {
        request: { method: 'GET', urlPath: '/api/v1/categories' },
        response: {
          status: 200,
          jsonBody: {
            categories: [{ index: 0, name: 'incoming', save_path: '/downloads/incoming' }],
            total: 1,
          },
        },
      },
      {
        request: { method: 'DELETE', urlPath: `/api/v1/shared/${NORMAL_HASH}` },
        response: { status: 200, body: '' },
      },
    ]);

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'aMule impossible date e2e',
      typeName: 'Amule',
      host: TEST_CONFIG.mocks.downloadClientUrl,
      password: 'admin',
    });
    expect(createRes.status).toBeLessThan(300);
    const clientId = (await createRes.json()).id as string;
    let ruleId: string | undefined;

    try {
      const rule = await createSeedingRule(token, clientId, rulePayload());
      expect(rule.status, `createSeedingRule: ${rule.status}`).toBe(201);
      ruleId = (await rule.json()).id as string;

      await runJob(token, 'DownloadCleaner');

      const normalDeletes = await dlc.findRequests({ method: 'DELETE', urlPath: `/api/v1/shared/${NORMAL_HASH}` });
      expect(normalDeletes, 'the normal finished file was not deleted').toHaveLength(1);
      const badDeletes = await dlc.findRequests({ method: 'DELETE', urlPath: `/api/v1/shared/${BAD_HASH}` });
      expect(badDeletes, 'the file with an impossible date was deleted').toHaveLength(0);
    } finally {
      if (ruleId) {
        await deleteSeedingRule(token, ruleId);
      }
      await deleteDownloadClient(token, clientId);
    }
  });
});
