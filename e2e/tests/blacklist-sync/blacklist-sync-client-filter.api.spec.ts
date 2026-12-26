import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { BlocklistStubs, DownloadClientStubs, type WireMockClient } from '../helpers/mocks';
import { adminTokens } from '../helpers/test-lifecycle';

const BLACKLIST_PATH = `${TEST_CONFIG.mocks.blocklistUrl}/blacklist`;
const PATTERNS = ['*.exe', '*.e2e-client-filter'];

function qbitStubs(): Parameters<WireMockClient['stubMany']>[0] {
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

function excludedFileNames(body: string | undefined): string | undefined {
  const form = new URLSearchParams(body ?? '');
  const json = form.get('json');
  if (!json) {
    return undefined;
  }
  const prefs = JSON.parse(json) as { excluded_file_names?: string };
  return prefs.excluded_file_names;
}

test.describe.serial('BlacklistSync: client filtering and path changes', () => {
  let originalConfig: Record<string, unknown>;
  const clientIds: string[] = [];

  test.beforeAll(async () => {
    const api = new CleanuparrApi({ token: adminTokens().accessToken });
    originalConfig = await (await api.blacklistSync.getConfig()).json();
  });

  test.afterEach(async ({ api }) => {
    for (const id of clientIds.splice(0)) {
      await api.downloadClient.delete(id).catch(() => undefined);
    }
    await api.blacklistSync.updateConfig(originalConfig).catch(() => undefined);
  });

  test.afterAll(async ({ api }) => {
    await api.blacklistSync.updateConfig(originalConfig).catch(() => undefined);
  });

  async function enableSyncWithRun(api: CleanuparrApi, path: string): Promise<void> {
    const disable = await api.blacklistSync.updateConfig({ enabled: false, blacklistPath: null });
    expect(disable.ok).toBe(true);
    const before = await completedRuns(api);
    const res = await api.blacklistSync.updateConfig({ enabled: true, blacklistPath: path });
    expect(res.ok).toBe(true);
    await waitForCompletedRun(api, before);
  }

  test('syncs only enabled qBittorrent clients while ignoring disabled and Transmission clients', async ({ api, mocks }) => {
    const suffix = Date.now().toString(36);
    await mocks.blocklist.stub(BlocklistStubs.blocklistResponseStub(PATTERNS.join('\n')));
    await enableSyncWithRun(api, BLACKLIST_PATH);

    await Promise.all([mocks.downloadClient.stubMany(qbitStubs()), mocks.arr.stubMany(qbitStubs())]);

    const disabled = await api.downloadClient.create(
      buildDownloadClientPayload('qbittorrent', {
        name: `disabled-qbit-${suffix}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'admin',
        enabled: false,
      }),
    );
    expect(disabled.status).toBeLessThan(300);
    const disabledId = (await disabled.json()).id as string;
    clientIds.push(disabledId);

    const transmission = await api.downloadClient.create(
      buildDownloadClientPayload('transmission', {
        name: `enabled-transmission-${suffix}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        urlBase: 'transmission',
        username: 'transmission',
        password: 'transmission',
        enabled: true,
      }),
    );
    expect(transmission.status).toBeLessThan(300);
    const transmissionId = (await transmission.json()).id as string;
    clientIds.push(transmissionId);

    const control = await api.downloadClient.create(
      buildDownloadClientPayload('qbittorrent', {
        name: `enabled-qbit-control-${suffix}`,
        host: TEST_CONFIG.mocks.arrUrl,
        username: 'admin',
        password: 'admin',
        enabled: true,
      }),
    );
    expect(control.status).toBeLessThan(300);
    const controlId = (await control.json()).id as string;
    clientIds.push(controlId);

    const before = await completedRuns(api);
    const trigger = await api.jobs.trigger('BlacklistSynchronizer');
    expect(trigger.status).toBeLessThan(300);
    await waitForCompletedRun(api, before);

    const controlPrefs = await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v2/app/setPreferences' });
    expect(controlPrefs).toHaveLength(1);
    expect(excludedFileNames(controlPrefs[0].body)).toBe(PATTERNS.join('\n'));

    expect(
      await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/api/v2/auth/login' }),
      'a disabled qBittorrent or non-qBittorrent client was asked to log in',
    ).toHaveLength(0);
    expect(
      await mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/api/v2/app/setPreferences' }),
      'a disabled qBittorrent or non-qBittorrent client was rewritten',
    ).toHaveLength(0);
  });
});
