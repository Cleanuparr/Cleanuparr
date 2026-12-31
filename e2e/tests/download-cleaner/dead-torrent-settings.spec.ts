import { test, expect } from '@playwright/test';
import { randomBytes } from 'node:crypto';
import {
  loginAndGetToken,
  createDownloadClient,
  updateDeadTorrentConfig,
  runJob,
} from '../helpers/app-api';
import {
  CleanerConfigSnapshot,
  clearDownloadClients,
  enableDownloadCleaner,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { WireMockClient, type Mapping } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';

const dlc = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);
const DEFAULT_TARGET = 'cleanuparr-dead';

interface FakeDeadTorrent {
  hash: string;
  name: string;
  category: string;
}

function fakeTorrent(torrent: FakeDeadTorrent): Record<string, unknown> {
  return {
    hash: torrent.hash,
    name: torrent.name,
    size: 32_768,
    progress: 1,
    dlspeed: 0,
    upspeed: 0,
    ratio: 0,
    state: 'uploading',
    category: torrent.category,
    tags: '',
    save_path: '/downloads',
    seeding_time: 3600,
    downloaded: 32_768,
    num_complete: 0,
  };
}

function deadStubs(torrents: FakeDeadTorrent[]): Mapping[] {
  return [
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/api/v2/torrents/info' },
      response: { status: 200, jsonBody: torrents.map(fakeTorrent) },
    },
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/api/v2/torrents/trackers' },
      response: {
        status: 200,
        jsonBody: [{ url: 'http://tracker.example/announce', status: 2, num_peers: 0, num_seeds: 0, msg: '' }],
      },
    },
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/api/v2/torrents/properties' },
      response: { status: 200, jsonBody: { save_path: '/downloads', total_size: 32_768, is_private: false } },
    },
    {
      priority: 1,
      request: { method: 'GET', urlPath: '/api/v2/torrents/categories' },
      response: { status: 200, jsonBody: {} },
    },
    {
      priority: 1,
      request: { method: 'POST', urlPath: '/api/v2/torrents/createCategory' },
      response: { status: 200, body: '' },
    },
    {
      priority: 1,
      request: { method: 'POST', urlPath: '/api/v2/torrents/setCategory' },
      response: { status: 200, body: '' },
    },
  ];
}

function newHash(): string {
  return randomBytes(20).toString('hex');
}

async function createClient(
  token: string,
  name: string,
  options: {
    enabled: boolean;
    targetCategory: string;
    categories: string[];
    maxStrikes: number;
  },
): Promise<string> {
  const res = await createDownloadClient(token, {
    enabled: true,
    name,
    typeName: 'qBittorrent',
    host: TEST_CONFIG.mocks.downloadClientUrl,
  });
  expect(res.status, `createDownloadClient: ${res.status}`).toBeLessThan(300);
  const clientId = (await res.json()).id as string;

  const configRes = await updateDeadTorrentConfig(token, clientId, {
    enabled: options.enabled,
    targetCategory: options.targetCategory,
    useTag: false,
    ignoreSeeders: false,
    maxStrikes: options.maxStrikes,
    categories: options.categories,
  });
  expect(configRes.status, `updateDeadTorrentConfig: ${configRes.status}`).toBe(200);
  return clientId;
}

async function movedCategories(): Promise<Map<string, string>> {
  const requests = await dlc.findRequests({ method: 'POST', urlPath: '/api/v2/torrents/setCategory' });
  const moved = new Map<string, string>();
  for (const request of requests) {
    const params = new URLSearchParams(request.body ?? '');
    const category = params.get('category') ?? '';
    for (const hash of (params.get('hashes') ?? '').split('|')) {
      if (hash) {
        moved.set(hash.toLowerCase(), category);
      }
    }
  }
  return moved;
}

test.describe.serial('Dead torrent settings', () => {
  let token: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await dlc.waitReady();
  });

  test.afterEach(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => clearDownloadClients(token),
      () => dlc.resetAll(),
    ]);
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => restoreDownloadCleaner(token, previousCleaner),
    ]);
  });

  test('a disabled config moves nothing while an enabled one moves its torrent in the same runs', async () => {
    test.setTimeout(180_000);

    const disabledHash = newHash();
    const enabledHash = newHash();
    const disabledCategory = 'dead-disabled';
    const enabledCategory = 'dead-enabled';
    await dlc.resetAll();
    await dlc.stubMany(deadStubs([
      { hash: disabledHash, name: 'dead-disabled', category: disabledCategory },
      { hash: enabledHash, name: 'dead-enabled', category: enabledCategory },
    ]));

    await createClient(token, 'dead disabled e2e', {
      enabled: false,
      targetCategory: DEFAULT_TARGET,
      categories: [disabledCategory],
      maxStrikes: 3,
    });
    await createClient(token, 'dead enabled e2e', {
      enabled: true,
      targetCategory: DEFAULT_TARGET,
      categories: [enabledCategory],
      maxStrikes: 3,
    });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'DownloadCleaner');
    }

    const moved = await movedCategories();
    expect(moved.get(enabledHash), 'the enabled client never moved its dead torrent').toBe(DEFAULT_TARGET);
    expect(moved.has(disabledHash), 'the disabled client moved its dead torrent').toBe(false);
  });

  test('a dead torrent in an unconfigured category stays while a configured one moves', async () => {
    test.setTimeout(180_000);

    const configuredHash = newHash();
    const unconfiguredHash = newHash();
    const configuredCategory = 'dead-configured';
    const unconfiguredCategory = 'dead-unconfigured';
    await dlc.resetAll();
    await dlc.stubMany(deadStubs([
      { hash: configuredHash, name: 'dead-configured', category: configuredCategory },
      { hash: unconfiguredHash, name: 'dead-unconfigured', category: unconfiguredCategory },
    ]));

    await createClient(token, 'dead category filter e2e', {
      enabled: true,
      targetCategory: DEFAULT_TARGET,
      categories: [configuredCategory],
      maxStrikes: 3,
    });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'DownloadCleaner');
    }

    const moved = await movedCategories();
    expect(moved.get(configuredHash), 'the configured category torrent never moved').toBe(DEFAULT_TARGET);
    expect(moved.has(unconfiguredHash), 'the torrent in an unconfigured category moved').toBe(false);
  });

  test('maxStrikes 4 moves the torrent on the fourth run and not on the third', async () => {
    test.setTimeout(240_000);

    const fourHash = newHash();
    const threeHash = newHash();
    await dlc.resetAll();
    await dlc.stubMany(deadStubs([
      { hash: fourHash, name: 'dead-four-strikes', category: 'dead-four' },
      { hash: threeHash, name: 'dead-three-strikes', category: 'dead-three' },
    ]));

    await createClient(token, 'dead four strikes e2e', {
      enabled: true,
      targetCategory: DEFAULT_TARGET,
      categories: ['dead-four'],
      maxStrikes: 4,
    });
    await createClient(token, 'dead three strikes control e2e', {
      enabled: true,
      targetCategory: DEFAULT_TARGET,
      categories: ['dead-three'],
      maxStrikes: 3,
    });

    for (let run = 1; run <= 4; run++) {
      await runJob(token, 'DownloadCleaner');
      const moved = await movedCategories();
      if (run < 3) {
        expect(moved.has(fourHash), `four-strike torrent moved on run ${run}`).toBe(false);
      }
      if (run === 3) {
        expect(moved.get(threeHash), 'the three-strike control did not move on the third run').toBe(DEFAULT_TARGET);
        expect(moved.has(fourHash), 'the four-strike torrent moved on the third run').toBe(false);
      }
      if (run === 4) {
        expect(moved.get(fourHash), 'the four-strike torrent did not move on the fourth run').toBe(DEFAULT_TARGET);
      }
    }
  });

  test('a target category other than cleanuparr-dead is the one used', async () => {
    test.setTimeout(180_000);

    const defaultHash = newHash();
    const customHash = newHash();
    const customTarget = 'dead-custom-target';
    await dlc.resetAll();
    await dlc.stubMany(deadStubs([
      { hash: defaultHash, name: 'dead-default-target', category: 'dead-default-src' },
      { hash: customHash, name: 'dead-custom-target', category: 'dead-custom-src' },
    ]));

    await createClient(token, 'dead default target e2e', {
      enabled: true,
      targetCategory: DEFAULT_TARGET,
      categories: ['dead-default-src'],
      maxStrikes: 3,
    });
    await createClient(token, 'dead custom target e2e', {
      enabled: true,
      targetCategory: customTarget,
      categories: ['dead-custom-src'],
      maxStrikes: 3,
    });

    for (let run = 0; run < 3; run++) {
      await runJob(token, 'DownloadCleaner');
    }

    const moved = await movedCategories();
    expect(moved.get(defaultHash), 'the default-target torrent did not use cleanuparr-dead').toBe(DEFAULT_TARGET);
    expect(moved.get(customHash), 'the custom-target torrent did not use its configured category').toBe(customTarget);
    expect(moved.get(customHash)).not.toBe(DEFAULT_TARGET);
  });
});
