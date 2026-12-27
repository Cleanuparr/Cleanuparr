import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { BlocklistStubs } from '../helpers/mocks';
import type { WireMockClient } from '../helpers/mocks';
import { adminTokens } from '../helpers/test-lifecycle';

const PATTERNS_A = ['*.aaa', '*.e2e-blacklist-a'];
const PATTERNS_B = ['*.bbb', '*.e2e-blacklist-b'];

function qbitStubs(): Parameters<WireMockClient['stubMany']>[0] {
  return [
    {
      request: { method: 'POST', urlPath: '/api/v2/auth/login' },
      response: {
        status: 200,
        body: 'Ok.',
        headers: { 'Content-Type': 'text/plain', 'Set-Cookie': 'SID=test-sid; Path=/' },
      },
    },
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

test.describe.serial('BlacklistSync: path change runs and history cleanup', () => {
  let originalConfig: Record<string, unknown>;
  let originalDryRun: boolean;
  let clientId: string | undefined;

  test.beforeAll(async () => {
    const api = new CleanuparrApi({ token: adminTokens().accessToken });
    originalConfig = await (await api.blacklistSync.getConfig()).json();
    const general = await api.general.getJsonConfig();
    originalDryRun = Boolean(general.dryRun);
  });

  test.beforeEach(async ({ api }) => {
    await api.general.patch({ dryRun: false });
    const disabled = await api.blacklistSync.updateConfig({ enabled: false, blacklistPath: null });
    expect(disabled.ok).toBe(true);
  });

  test.afterEach(async ({ api }) => {
    if (clientId) {
      await api.downloadClient.delete(clientId).catch(() => undefined);
      clientId = undefined;
    }
    await api.blacklistSync.updateConfig(originalConfig).catch(() => undefined);
    await api.general.patch({ dryRun: originalDryRun }).catch(() => undefined);
  });

  test('changing the path while enabled runs the sync and forgets the old path history', async ({ api, mocks }) => {
    const pathA = `${TEST_CONFIG.mocks.blocklistUrl}/blacklist-a`;
    const pathB = `${TEST_CONFIG.mocks.blocklistUrl}/blacklist-b`;

    await mocks.blocklist.stubMany([
      BlocklistStubs.blocklistResponseStub(PATTERNS_A.join('\n'), '/blacklist-a'),
      BlocklistStubs.blocklistResponseStub(PATTERNS_B.join('\n'), '/blacklist-b'),
    ]);
    await mocks.downloadClient.stubMany(qbitStubs());

    const created = await api.downloadClient.create(
      buildDownloadClientPayload('qbittorrent', {
        name: `blacklist-path-change-${Date.now()}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'admin',
      }),
    );
    expect(created.status).toBeLessThan(300);
    clientId = (await created.json()).id as string;

    const beforeA = await completedRuns(api);
    const enable = await api.blacklistSync.updateConfig({ enabled: true, blacklistPath: pathA });
    expect(enable.ok).toBe(true);
    await waitForCompletedRun(api, beforeA);
    const prefsA = await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/api/v2/app/setPreferences' });
    expect(prefsA).toHaveLength(1);
    expect(excludedFileNames(prefsA[0].body)).toBe(PATTERNS_A.join('\n'));
    await mocks.downloadClient.resetRequests();

    // A path change while enabled must trigger a run without a manual job trigger.
    const beforeB = await completedRuns(api);
    const changeToB = await api.blacklistSync.updateConfig({ enabled: true, blacklistPath: pathB });
    expect(changeToB.ok).toBe(true);
    await waitForCompletedRun(api, beforeB);
    const prefsB = await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/api/v2/app/setPreferences' });
    expect(prefsB).toHaveLength(1);
    expect(excludedFileNames(prefsB[0].body)).toBe(PATTERNS_B.join('\n'));
    await mocks.downloadClient.resetRequests();

    // The old path's history row was deleted during the B run, so A syncs again.
    const beforeA2 = await completedRuns(api);
    const backToA = await api.blacklistSync.updateConfig({ enabled: true, blacklistPath: pathA });
    expect(backToA.ok).toBe(true);
    await waitForCompletedRun(api, beforeA2);
    const prefsA2 = await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/api/v2/app/setPreferences' });
    expect(prefsA2, 'the reverted path was skipped as already synced').toHaveLength(1);
    expect(excludedFileNames(prefsA2[0].body)).toBe(PATTERNS_A.join('\n'));
  });
});
