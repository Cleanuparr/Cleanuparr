import { randomUUID } from 'node:crypto';
import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';
import { adminTokens, appLogsSince } from '../helpers/test-lifecycle';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import {
  BlocklistStubs,
  DownloadClientStubs,
  type Mapping,
  type WireMockClient,
} from '../helpers/mocks';

const BLACKLIST_PATH = `${TEST_CONFIG.mocks.blocklistUrl}/blacklist`;
const BLOCKLIST_PATTERNS = ['*.exe', '*.e2e-blacklist'];

function currentTestId(): string {
  return `${Date.now()}-${randomUUID().slice(0, 8)}`;
}

function qbitStubs(): Mapping[] {
  return [
    DownloadClientStubs.qbitLoginOkStub(),
    {
      request: { method: 'GET', urlPath: '/version/api' },
      response: { status: 200, body: '25', headers: { 'Content-Type': 'text/plain' } },
    },
    {
      request: { method: 'GET', urlPath: '/api/v2/app/webapiVersion' },
      response: { status: 200, body: '2.11.0', headers: { 'Content-Type': 'text/plain' } },
    },
    {
      request: { method: 'POST', urlPath: '/api/v2/app/setPreferences' },
      response: { status: 200, body: '' },
    },
  ];
}

async function stubHealthyQbit(mock: WireMockClient): Promise<void> {
  await mock.stubMany(qbitStubs());
}

async function createQbitClient(api: CleanuparrApi, name: string, host: string): Promise<string> {
  const res = await api.downloadClient.create(
    buildDownloadClientPayload('qbittorrent', {
      name,
      host,
      username: 'admin',
      password: 'admin',
    }),
  );
  expect(res.status).toBeLessThan(300);
  const client = await res.json();
  return client.id;
}

function excludedFileNames(body: string | undefined): string | undefined {
  const form = new URLSearchParams(body ?? '');
  const json = form.get('json');
  if (!json) {
    return undefined;
  }
  const prefs = JSON.parse(json) as { excluded_file_names?: string };
  return prefs.excluded_file_names;
}

async function completedRuns(api: CleanuparrApi): Promise<number> {
  const body = await (await api.stats.get()).json();
  const byType: Record<string, { completed: number }> = body.jobs?.byType ?? {};
  return byType.BlacklistSynchronizer?.completed ?? 0;
}

async function waitForCompletedRun(api: CleanuparrApi, before: number): Promise<void> {
  await expect
    .poll(async () => completedRuns(api), { timeout: 20_000, intervals: [250] })
    .toBeGreaterThan(before);
}

async function disableSync(api: CleanuparrApi): Promise<void> {
  const res = await api.blacklistSync.updateConfig({ enabled: false, blacklistPath: null });
  expect(res.ok).toBe(true);
}

async function enableSyncWithIdleRun(api: CleanuparrApi, path: string): Promise<void> {
  await disableSync(api);
  const before = await completedRuns(api);
  const res = await api.blacklistSync.updateConfig({ enabled: true, blacklistPath: path });
  expect(res.ok).toBe(true);
  await waitForCompletedRun(api, before);
}

test.describe.serial('BlacklistSync: execution', () => {
  let setupApi: CleanuparrApi;
  let originalConfig: Record<string, unknown>;
  let originalDryRun: boolean;

  test.beforeAll(async () => {
    setupApi = new CleanuparrApi({ token: adminTokens().accessToken });
    originalConfig = await (await setupApi.blacklistSync.getConfig()).json();
    const general = await setupApi.general.getJsonConfig();
    originalDryRun = Boolean(general.dryRun);
  });

  test.afterAll(async () => {
    await setupApi.blacklistSync.updateConfig(originalConfig);
    await setupApi.general.patch({ dryRun: originalDryRun });
  });

  test('a disabled sync writes nothing even when a qBittorrent client exists', async ({ api, mocks }) => {
    await disableSync(api);
    const suffix = currentTestId();
    const clientId = await createQbitClient(api, `e2e-sync-disabled-${suffix}`, TEST_CONFIG.mocks.downloadClientUrl);
    try {
      await stubHealthyQbit(mocks.downloadClient);
      const before = await completedRuns(api);
      const trigger = await api.jobs.trigger('BlacklistSynchronizer');
      expect(trigger.status).toBeLessThan(300);
      await waitForCompletedRun(api, before);

      expect(
        await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/api/v2/auth/login' }),
      ).toHaveLength(0);
      expect(
        await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/api/v2/app/setPreferences' }),
      ).toHaveLength(0);
    } finally {
      await api.downloadClient.delete(clientId);
      await api.blacklistSync.updateConfig(originalConfig);
    }
  });

  test('enabling with an empty path is rejected and the config stays unchanged', async ({ api }) => {
    await disableSync(api);
    const before = await (await api.blacklistSync.getConfig()).json();

    for (const path of ['', '   ']) {
      const res = await api.blacklistSync.updateConfig({ enabled: true, blacklistPath: path });
      expect(res.status).toBe(400);
      expect(await res.text()).toContain('Blacklist sync is enabled but the path is not configured');
    }

    const after = await (await api.blacklistSync.getConfig()).json();
    expect(after).toEqual(before);
    await api.blacklistSync.updateConfig(originalConfig);
  });

  test('a second run with the same list writes nothing while a new client is synced', async ({ api, mocks }) => {
    await mocks.blocklist.stub(BlocklistStubs.blocklistResponseStub(BLOCKLIST_PATTERNS.join('\n')));
    await enableSyncWithIdleRun(api, BLACKLIST_PATH);

    const suffix = currentTestId();
    const firstId = await createQbitClient(api, `e2e-sync-first-${suffix}`, TEST_CONFIG.mocks.downloadClientUrl);
    let secondId: string | undefined;
    try {
      await stubHealthyQbit(mocks.downloadClient);
      await stubHealthyQbit(mocks.arr);

      const beforeFirst = await completedRuns(api);
      const firstTrigger = await api.jobs.trigger('BlacklistSynchronizer');
      expect(firstTrigger.status).toBeLessThan(300);
      await waitForCompletedRun(api, beforeFirst);

      const firstPrefs = await mocks.downloadClient.findRequests({
        method: 'POST',
        urlPath: '/api/v2/app/setPreferences',
      });
      expect(firstPrefs).toHaveLength(1);
      expect(excludedFileNames(firstPrefs[0].body)).toBe(BLOCKLIST_PATTERNS.join('\n'));

      await mocks.downloadClient.resetRequests();
      await mocks.arr.resetRequests();

      secondId = await createQbitClient(api, `e2e-sync-second-${suffix}`, TEST_CONFIG.mocks.arrUrl);
      const beforeSecond = await completedRuns(api);
      const secondTrigger = await api.jobs.trigger('BlacklistSynchronizer');
      expect(secondTrigger.status).toBeLessThan(300);
      await waitForCompletedRun(api, beforeSecond);

      const secondPrefs = await mocks.arr.findRequests({
        method: 'POST',
        urlPath: '/api/v2/app/setPreferences',
      });
      expect(secondPrefs).toHaveLength(1);
      expect(excludedFileNames(secondPrefs[0].body)).toBe(BLOCKLIST_PATTERNS.join('\n'));

      expect(
        await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/api/v2/app/setPreferences' }),
      ).toHaveLength(0);
    } finally {
      if (secondId) {
        await api.downloadClient.delete(secondId);
      }
      await api.downloadClient.delete(firstId);
      await api.blacklistSync.updateConfig(originalConfig);
    }
  });

  test('dry run writes nothing while the sync skips its client update', async ({ api, mocks }) => {
    await disableSync(api);
    await api.general.patch({ dryRun: true });
    await mocks.blocklist.stub(BlocklistStubs.blocklistResponseStub(BLOCKLIST_PATTERNS.join('\n')));
    let clientId: string | undefined;

    try {
      await enableSyncWithIdleRun(api, BLACKLIST_PATH);
      await stubHealthyQbit(mocks.downloadClient);
      const suffix = currentTestId();
      clientId = await createQbitClient(api, `e2e-sync-dry-${suffix}`, TEST_CONFIG.mocks.downloadClientUrl);

      const startedAt = new Date().toISOString();
      const before = await completedRuns(api);
      const trigger = await api.jobs.trigger('BlacklistSynchronizer');
      expect(trigger.status).toBeLessThan(300);
      await waitForCompletedRun(api, before);

      expect(
        await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/api/v2/auth/login' }),
      ).toHaveLength(0);
      expect(
        await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/api/v2/app/setPreferences' }),
      ).toHaveLength(0);
      await expect.poll(() => appLogsSince(startedAt), { timeout: 15_000 }).toContain('skipping method: SyncBlacklist');
    } finally {
      if (clientId) {
        await api.downloadClient.delete(clientId);
      }
      await api.blacklistSync.updateConfig(originalConfig);
      await api.general.patch({ dryRun: originalDryRun });
    }
  });

  test('a failing qBittorrent client does not stop the next client from syncing', async ({ api, mocks }) => {
    await mocks.blocklist.stub(BlocklistStubs.blocklistResponseStub(BLOCKLIST_PATTERNS.join('\n')));
    await enableSyncWithIdleRun(api, BLACKLIST_PATH);

    const suffix = currentTestId();
    let failingId: string | undefined;
    let healthyId: string | undefined;
    try {
      await stubHealthyQbit(mocks.downloadClient);
      await mocks.arr.stub({
        request: { method: 'POST', urlPath: '/api/v2/auth/login' },
        response: { status: 500, body: 'login failed' },
      });

      failingId = await createQbitClient(api, `e2e-sync-failing-${suffix}`, TEST_CONFIG.mocks.arrUrl);
      healthyId = await createQbitClient(api, `e2e-sync-healthy-${suffix}`, TEST_CONFIG.mocks.downloadClientUrl);

      const before = await completedRuns(api);
      const trigger = await api.jobs.trigger('BlacklistSynchronizer');
      expect(trigger.status).toBeLessThan(300);
      await waitForCompletedRun(api, before);

      expect(
        (await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v2/auth/login' })).length,
      ).toBeGreaterThan(0);
      expect(
        await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v2/app/setPreferences' }),
      ).toHaveLength(0);

      const healthyPrefs = await mocks.downloadClient.findRequests({
        method: 'POST',
        urlPath: '/api/v2/app/setPreferences',
      });
      expect(healthyPrefs).toHaveLength(1);
      expect(excludedFileNames(healthyPrefs[0].body)).toBe(BLOCKLIST_PATTERNS.join('\n'));
    } finally {
      if (healthyId) {
        await api.downloadClient.delete(healthyId);
      }
      if (failingId) {
        await api.downloadClient.delete(failingId);
      }
      await api.blacklistSync.updateConfig(originalConfig);
    }
  });
});
