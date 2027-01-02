import { resolve } from 'node:path';
import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { DownloadClientStubs, type MockServers, type Mapping } from '../helpers/mocks';
import { mkdirShared, writeFileShared } from '../helpers/shared-volume';
import { test, expect, TEST_CONFIG } from '../fixtures/base';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const BLOCKLIST_REL_PATH = 'blacklist-sync/manual-run-blocklist.txt';
const APP_BLOCKLIST_PATH = `/e2e-downloads/${BLOCKLIST_REL_PATH}`;
const PATTERN = '*.manualrunblacklist';

let baseline: Record<string, unknown>;
let token: string;
let admin: CleanuparrApi;
let clientId: string;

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

function excludedFileNames(body: string | undefined): string | undefined {
  const form = new URLSearchParams(body ?? '');
  const json = form.get('json');
  if (!json) {
    return undefined;
  }
  const prefs = JSON.parse(json) as { excluded_file_names?: string };
  return prefs.excluded_file_names;
}

async function syncedPatterns(mocks: MockServers): Promise<string | undefined> {
  const requests = await mocks.downloadClient.findRequests({
    method: 'POST',
    urlPath: '/api/v2/app/setPreferences',
  });
  return requests.length > 0 ? excludedFileNames(requests[requests.length - 1].body) : undefined;
}

async function finishedRuns(): Promise<number> {
  const body = (await (await admin.stats.get({ hours: 24 })).json()) as {
    jobs?: { byType?: Record<string, { completed?: number; failed?: number } | undefined> };
  };
  const runs = body.jobs?.byType?.BlacklistSynchronizer;
  return (runs?.completed ?? 0) + (runs?.failed ?? 0);
}

async function setConfig(enabled: boolean, blacklistPath: string | null): Promise<void> {
  const res = await admin.blacklistSync.updateConfig({ enabled, blacklistPath });
  expect(res.ok, `blacklist sync config update: ${res.status} ${await res.text()}`).toBe(true);
}

function writeBlocklist(pattern: string): void {
  writeFileShared(resolve(HOST_DOWNLOADS, BLOCKLIST_REL_PATH), pattern ? `${pattern}\n` : '');
}

test.describe.serial('Blacklist Sync manual run while turned off', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baseline = await (await admin.blacklistSync.getConfig()).json();
    mkdirShared(resolve(HOST_DOWNLOADS, 'blacklist-sync'));

    const created = await admin.downloadClient.create(
      buildDownloadClientPayload('qbittorrent', {
        name: `qbit-blacklist-manual-${Date.now()}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'admin',
        password: 'admin',
      }),
    );
    expect(created.status).toBeLessThan(300);
    clientId = (await created.json()).id as string;
  });

  test.afterEach(async () => {
    await admin.blacklistSync.updateConfig(baseline).catch(() => undefined);
  });

  test.afterAll(async () => {
    await admin.blacklistSync.updateConfig(baseline).catch(() => undefined);
    await admin.downloadClient.delete(clientId).catch(() => undefined);
    writeBlocklist('');
  });

  test('a manual run syncs while the feature is off', async ({ mocks }) => {
    test.setTimeout(120_000);
    writeBlocklist(PATTERN);
    await mocks.downloadClient.stubMany(qbitStubs());
    await setConfig(false, APP_BLOCKLIST_PATH);

    await runJob(token, 'BlacklistSynchronizer');

    await expect
      .poll(() => syncedPatterns(mocks), {
        message: 'the manual run never pushed the blacklist patterns to the qBittorrent client',
        timeout: 30_000,
        intervals: [250],
      })
      .toBe(PATTERN);

    const config = (await (await admin.blacklistSync.getConfig()).json()) as Record<string, unknown>;
    expect(config.enabled, 'the manual run changed the enabled setting').toBe(false);
  });

  test('a manual run without a path fails and reports the message', async ({ mocks }) => {
    test.setTimeout(120_000);
    await mocks.downloadClient.stubMany(qbitStubs());
    await setConfig(false, null);

    const before = await finishedRuns();
    const trigger = await admin.jobs.trigger('BlacklistSynchronizer');
    expect(trigger.ok, `trigger BlacklistSynchronizer: ${trigger.status} ${await trigger.text()}`).toBe(true);

    await expect
      .poll(finishedRuns, {
        message: 'the manual run without a path never finished',
        timeout: 30_000,
        intervals: [250],
      })
      .toBeGreaterThan(before);

    const job = (await (await admin.jobs.get('BlacklistSynchronizer')).json()) as {
      lastRunStatus?: string | null;
      lastRunError?: string | null;
    };
    expect(job.lastRunStatus).toBe('Failed');
    expect(job.lastRunError).toBe('Blacklist sync path is not configured');

    const requests = await mocks.downloadClient.findRequests({
      method: 'POST',
      urlPath: '/api/v2/app/setPreferences',
    });
    expect(requests, 'the failed run pushed patterns to the qBittorrent client').toHaveLength(0);
  });
});
