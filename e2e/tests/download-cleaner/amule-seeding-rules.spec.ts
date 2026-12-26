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

const SHARED_HASH = 'f'.repeat(32);
const SHARED_NAME = 'finished.epub';

function rulePayload(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    name: `amule-rule-${Date.now()}`,
    categories: ['incoming'],
    trackerPatterns: [],
    tagsAny: [],
    tagsAll: [],
    privacyType: 'Both',
    maxRatio: -1,
    minSeedTime: 0,
    maxSeedTime: 0,
    minSeeders: 0,
    maxInactiveDays: -1,
    action: 'Delete',
    deleteSourceFiles: true,
    ...overrides,
  };
}

test.describe.serial('aMule seeding rules', () => {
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

  test('rejects Stop, keeping files, tracker patterns and private privacy', async () => {
    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'aMule rule validation e2e',
      typeName: 'Amule',
      host: TEST_CONFIG.mocks.downloadClientUrl,
      password: 'admin',
    });
    expect(createRes.status).toBeLessThan(300);
    const clientId = (await createRes.json()).id as string;

    try {
      const rejected = [
        rulePayload({ action: 'Stop' }),
        rulePayload({ deleteSourceFiles: false }),
        rulePayload({ trackerPatterns: ['tracker.example.com'] }),
        rulePayload({ privacyType: 'Private' }),
      ];
      for (const payload of rejected) {
        const res = await createSeedingRule(token, clientId, payload);
        expect(res.status, `payload should be rejected: ${JSON.stringify(payload)}`).toBeGreaterThanOrEqual(400);
        expect(res.status).toBeLessThan(500);
      }
    } finally {
      await deleteDownloadClient(token, clientId);
    }
  });

  test('deletes a finished shared file with its confirmed target', async () => {
    test.setTimeout(120_000);
    const now = Math.floor(Date.now() / 1000);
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
        response: {
          status: 200,
          jsonBody: {
            shared: [
              {
                hash: SHARED_HASH,
                name: SHARED_NAME,
                size_bytes: 32_768,
                incomplete: false,
                uploaded_bytes_total: 0,
                shared_since_at: now - 3600,
              },
            ],
            total: 1,
          },
        },
      },
      {
        request: { method: 'GET', urlPath: `/api/v1/shared/${SHARED_HASH}` },
        response: {
          status: 200,
          jsonBody: {
            hash: SHARED_HASH,
            name: SHARED_NAME,
            size_bytes: 32_768,
            incomplete: false,
            uploaded_bytes_total: 0,
            shared_since_at: now - 3600,
            ecid: 4242,
            directory: '/downloads/incoming',
          },
        },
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
        request: { method: 'DELETE', urlPath: `/api/v1/shared/${SHARED_HASH}` },
        response: { status: 200, body: '' },
      },
    ]);

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'aMule seeding rule delete e2e',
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

      const deletes = await dlc.findRequests({ method: 'DELETE', urlPath: `/api/v1/shared/${SHARED_HASH}` });
      expect(deletes, 'the finished shared file was not deleted from aMule').toHaveLength(1);
      const body = JSON.parse(deletes[0].body ?? '{}') as Record<string, unknown>;
      expect(body).toEqual({
        confirmed_target: {
          ecid: 4242,
          name: SHARED_NAME,
          directory: '/downloads/incoming',
          incomplete: false,
        },
      });
      expect(
        await dlc.findRequests({ method: 'DELETE', urlPath: `/api/v1/downloads/${SHARED_HASH}` }),
        'a finished file was deleted through the download endpoint instead',
      ).toHaveLength(0);
    } finally {
      if (ruleId) {
        await deleteSeedingRule(token, ruleId);
      }
      await deleteDownloadClient(token, clientId);
    }
  });
});
