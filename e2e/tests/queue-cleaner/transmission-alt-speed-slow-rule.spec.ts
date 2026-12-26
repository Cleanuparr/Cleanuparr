import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import type { Mapping } from '../helpers/mocks/wiremock-client';
import {
  cleanupQueueCheckEnvironment,
  eventsFor,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubArrQueue,
  uniqueHash,
  waitForEventCount,
} from '../helpers/queue-check';
import { farFutureCron, test, expect, TEST_CONFIG } from '../fixtures/base';

const SESSION_ID = 'transmission-alt-speed-session';

interface MockTorrent {
  hash: string;
  name: string;
  downloadedEver: number;
}

function transmissionStubs(sessionArgs: string, torrents: MockTorrent[]): Mapping[] {
  const stubs: Mapping[] = torrents.map((torrent) => ({
    request: {
      method: 'POST',
      urlPath: '/transmission/rpc',
      headers: { 'X-Transmission-Session-Id': { equalTo: SESSION_ID } },
      bodyPatterns: [
        { matchesJsonPath: `$[?(@.method == 'torrent-get')]` },
        { matchesJsonPath: { expression: '$.arguments.ids[0]', equalTo: torrent.hash } },
      ],
    },
    response: {
      status: 200,
      jsonBody: {
        result: 'success',
        arguments: {
          torrents: [
            {
              id: 7,
              hashString: torrent.hash,
              name: torrent.name,
              status: 4,
              rateDownload: 1024,
              eta: 600,
              totalSize: 100_000,
              downloadedEver: torrent.downloadedEver,
              isPrivate: false,
              error: 0,
              errorString: '',
              downloadDir: '/downloads',
              secondsSeeding: 0,
              uploadRatio: 0,
              addedDate: 1_700_000_000,
              isFinished: false,
              files: [],
              fileStats: [],
              trackers: [],
              trackerStats: [],
              labels: [],
            },
          ],
          removed: [],
        },
      },
    },
    priority: 1,
  }));

  stubs.push(
    {
      request: {
        method: 'POST',
        urlPath: '/transmission/rpc',
        headers: { 'X-Transmission-Session-Id': { equalTo: SESSION_ID } },
        bodyPatterns: [{ matchesJsonPath: `$[?(@.method == 'session-get')]` }],
      },
      response: {
        status: 200,
        jsonBody: { result: 'success', arguments: { 'alt-speed-enabled': sessionArgs === 'active' } },
      },
      priority: 1,
    },
    {
      request: { method: 'POST', urlPath: '/transmission/rpc' },
      response: { status: 409, headers: { 'X-Transmission-Session-Id': SESSION_ID } },
      priority: 10,
    },
  );

  return stubs;
}

let baselineQc: Record<string, unknown>;
let token: string;
let admin: CleanuparrApi;
const ruleIds: string[] = [];

async function setQueueCleaner(): Promise<void> {
  const res = await admin.queueCleaner.updateConfig({
    ...baselineQc,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ignoredDownloads: [],
    failedImport: { ...(baselineQc.failedImport as Record<string, unknown>), maxStrikes: 0 },
  });
  expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
}

async function createSlowRule(overrides: Record<string, unknown>): Promise<void> {
  const res = await admin.queueCleaner.createRule('slow', {
    name: `transmission-slow-${Date.now()}-${ruleIds.length}`,
    enabled: true,
    maxStrikes: 3,
    privacyType: 'Public',
    contentType: 'All',
    minCompletionPercentage: 0,
    maxCompletionPercentage: 100,
    deletePrivateTorrentsFromClient: false,
    changeCategory: false,
    resetStrikesOnProgress: false,
    minSpeed: '100KB',
    maxTimeHours: 0,
    ignoreAboveSize: null,
    ignoreWhileAltSpeedActive: false,
    ...overrides,
  });
  const body = await res.text();
  expect(res.status, body).toBeLessThan(300);
  ruleIds.push((JSON.parse(body) as { id: string }).id);
}

test.describe.serial('Transmission slow rule and alternate speed limits', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baselineQc = await admin.queueCleaner.getJsonConfig();

    const clientName = `transmission-slow-${Date.now()}`;
    await setupQueueCheckEnvironment(admin, {
      clientName,
      client: buildDownloadClientPayload('transmission', {
        name: clientName,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        username: 'user',
        password: 'pass',
        urlBase: 'transmission',
      }),
    });
    await setQueueCleaner();
  });

  test.afterEach(async () => {
    await admin.queueCleaner.updateConfig(baselineQc);
    for (const id of ruleIds.splice(0)) {
      await admin.queueCleaner.deleteRule('slow', id);
    }
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baselineQc).catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
  });

  test('strikes a slow Transmission download and skips the rule while alternate speed is active', async ({ api, mocks }) => {
    const skippedHash = uniqueHash();
    const controlHash = uniqueHash();
    const torrents = [
      { hash: skippedHash, name: 'transmission-alt-skipped', downloadedEver: 25_000 },
      { hash: controlHash, name: 'transmission-slow-control', downloadedEver: 75_000 },
    ];

    await mocks.downloadClient.stubMany(transmissionStubs('active', torrents));
    await stubArrQueue(mocks, [
      { id: 3501, title: 'transmission-alt-skipped', downloadId: skippedHash, seriesId: 3, episodeId: 71 },
      { id: 3502, title: 'transmission-slow-control', downloadId: controlHash, seriesId: 3, episodeId: 72 },
    ]);
    await createSlowRule({
      minCompletionPercentage: 0,
      maxCompletionPercentage: 50,
      ignoreWhileAltSpeedActive: true,
    });
    await createSlowRule({
      minCompletionPercentage: 50,
      maxCompletionPercentage: 100,
      ignoreWhileAltSpeedActive: false,
    });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'QueueCleaner');
    }
    await waitForEventCount(api, 'SlowSpeedStrike', controlHash, 3);

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === 3502), {
        message: 'the slow Transmission control was never removed',
        timeout: 30_000,
      })
      .toBe(true);

    expect(await eventsFor(api, 'SlowSpeedStrike', skippedHash), 'alt speed active must skip the slow rule')
      .toHaveLength(0);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === 3501)).toBe(false);
  });
});
