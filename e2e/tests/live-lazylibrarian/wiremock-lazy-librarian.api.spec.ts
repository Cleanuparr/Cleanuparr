import { join } from 'node:path';
import { expect, test, TEST_CONFIG } from '../fixtures/base';
import type { CleanuparrApi } from '../helpers/api';
import { runJob } from '../helpers/app-api';
import {
  DEAD_ANNOUNCE,
  HOST_DOWNLOADS,
  addSeedingRule,
  addSeedingTorrent,
  createCleanerQBitClient,
  deleteClient,
  deleteRule,
  enableDownloadCleaner,
  isTorrentPresent,
  prepareQBit,
  resetQBitWorkspace,
  restoreDownloadCleaner,
} from '../helpers/download-cleaner';
import {
  createStallRule,
  MIN_MAX_STRIKES,
  pinQueueCleanerSchedule,
  qbittorrent,
  setSearchEnabled,
  torrentPresent,
} from '../helpers/live-lazylibrarian';
import type { WireMockClient } from '../helpers/mocks/wiremock-client';
import { eventsFor } from '../helpers/queue-check';
import { buildFolderTorrent } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';
import { adminTokens } from '../helpers/test-lifecycle';

const STUB_SOURCE_DIR = join(HOST_DOWNLOADS, 'wiremock-lazylibrarian-src');
const MOCK_API_KEY = 'wiremock-lazylibrarian-key';
const ANN = 'http://tracker.invalid/announce';

interface HistoryRow {
  BookID: string;
  NZBtitle: string;
  NZBurl: string;
  Status: string;
  NZBmode: string;
  Source: string;
  DownloadID: string;
  AuxInfo: string;
  Origin: string;
}

function historyRow(bookId: string, title: string, downloadId: string): HistoryRow {
  return {
    BookID: bookId,
    NZBtitle: title,
    NZBurl: '',
    Status: 'Snatched',
    NZBmode: 'Torrent',
    Source: 'QBITTORRENT',
    DownloadID: downloadId,
    AuxInfo: 'eBook',
    Origin: 'new',
  };
}

async function stubLazyLibrarian(mocks: { arr: WireMockClient }, rows: HistoryRow[]): Promise<void> {
  await mocks.arr.stubMany([
    {
      priority: 1,
      request: {
        method: 'GET',
        urlPath: '/api',
        queryParameters: { cmd: { equalTo: 'getHistory' } },
      },
      response: { status: 200, jsonBody: rows, headers: { 'Content-Type': 'application/json' } },
    },
    {
      priority: 1,
      request: {
        method: 'GET',
        urlPath: '/api',
        queryParameters: { cmd: { equalTo: 'getDownloadProgress' } },
      },
      response: { status: 200, jsonBody: { Success: true, Data: { progress: -1 } } },
    },
    {
      priority: 1,
      request: {
        method: 'GET',
        urlPath: '/api',
        queryParameters: { cmd: { equalTo: 'queueBook' } },
      },
      response: { status: 200, body: 'OK', headers: { 'Content-Type': 'text/plain' } },
    },
    {
      priority: 1,
      request: {
        method: 'GET',
        urlPath: '/api',
        queryParameters: { cmd: { equalTo: 'searchBook' } },
      },
      response: { status: 200, body: 'OK', headers: { 'Content-Type': 'text/plain' } },
    },
    {
      priority: 100,
      request: { method: 'GET', urlPath: '/api' },
      response: { status: 200, body: 'OK', headers: { 'Content-Type': 'text/plain' } },
    },
  ]);
}

function apiCalls(requests: Array<{ url: string }>, cmd: string): URLSearchParams[] {
  return requests
    .map((request) => new URL(request.url, 'http://wiremock').searchParams)
    .filter((params) => params.get('cmd') === cmd);
}

async function arrangeMockInstance(api: CleanuparrApi, suffix: string): Promise<{ instanceId: string; clientId: string }> {
  const instance = await (
    await api.arr.createInstance('lazylibrarian', {
      name: `mock lazylibrarian ${suffix}`,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: MOCK_API_KEY,
      version: 1,
      enabled: true,
    })
  ).json();

  try {
    const token = adminTokens().accessToken;
    const clientId = await createCleanerQBitClient(token, qbittorrent, `mock lazylibrarian qbit ${suffix}`);
    return { instanceId: instance.id, clientId };
  } catch (error) {
    await api.arr.deleteInstance('lazylibrarian', instance.id);
    throw error;
  }
}

async function addStalledTorrent(name: string, isPrivate: boolean): Promise<{ infoHash: string; contentPath: string }> {
  mkdirShared(STUB_SOURCE_DIR);
  const fx = buildFolderTorrent(STUB_SOURCE_DIR, name, 32_768, ANN, isPrivate);
  await qbittorrent.addStalledTorrent({ metainfo: fx.metainfo, savePath: '/downloads', category: '' });
  await expect
    .poll(() => qbittorrent.getState(fx.infoHash), {
      message: `${name} never stalled in qBittorrent`,
      timeout: 60_000,
      intervals: [500],
    })
    .toBe('stalledDL');
  return fx;
}

async function restoreSeeker(api: CleanuparrApi, original: Record<string, unknown>): Promise<void> {
  await api.seeker.updateConfig(original);
}

test.describe.serial('WireMock LazyLibrarian: Download Cleaner claims and Queue Cleaner grouping', () => {
  let token: string;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = adminTokens().accessToken;
    await qbittorrent.ready();
    await qbittorrent.clearAllTorrents();
  });

  test.afterEach(async () => {
    await qbittorrent.clearAllTorrents().catch(() => undefined);
  });

  test('does not clean a torrent whose hash a LazyLibrarian stolen row claims', async ({ api, mocks }) => {
    test.setTimeout(120_000);
    const suffix = Date.now().toString(36);
    const hostSlug = `mock-ll-claims-${suffix}`;
    const hostDir = join(HOST_DOWNLOADS, 'qbittorrent', hostSlug);
    const cleaner = await enableDownloadCleaner(token);
    let instanceId: string | undefined;
    let clientId: string | undefined;
    let ruleId: string | undefined;
    const previousSeeker = await api.seeker.getConfig().then((res) => res.json());

    try {
      await setSearchEnabled(api, false);
      await qbittorrent.ready();
      await qbittorrent.clearAllTorrents();
      await prepareQBit(qbittorrent, hostDir);

      const arranged = await arrangeMockInstance(api, `${suffix}-claims`);
      instanceId = arranged.instanceId;
      clientId = arranged.clientId;

      const category = `claimed-${suffix}`;
      const claimed = await addSeedingTorrent(qbittorrent, {
        hostSavePath: hostDir,
        clientSavePath: `/downloads/${hostSlug}`,
        name: `claimed-${suffix}`,
        category,
        announce: DEAD_ANNOUNCE,
      });
      const control = await addSeedingTorrent(qbittorrent, {
        hostSavePath: hostDir,
        clientSavePath: `/downloads/${hostSlug}`,
        name: `control-${suffix}`,
        category,
        announce: DEAD_ANNOUNCE,
      });

      await stubLazyLibrarian(mocks, [historyRow(`book-${suffix}`, 'Claimed Book', claimed.infoHash)]);
      ruleId = await addSeedingRule(token, clientId, {
        name: `claimed skip ${suffix}`,
        categories: [category],
        maxSeedTime: 0,
        action: 'Delete',
      });

      await runJob(token, 'DownloadCleaner');

      expect(await isTorrentPresent(qbittorrent, control.infoHash), 'the unclaimed control torrent survived').toBe(false);
      expect(await isTorrentPresent(qbittorrent, claimed.infoHash), 'the claimed torrent was removed').toBe(true);
    } finally {
      await deleteRule(token, ruleId);
      await deleteClient(token, clientId);
      if (instanceId) {
        await api.arr.deleteInstance('lazylibrarian', instanceId).catch(() => undefined);
      }
      await restoreDownloadCleaner(token, cleaner);
      await restoreSeeker(api, previousSeeker);
      await qbittorrent.clearAllTorrents().catch(() => undefined);
      await resetQBitWorkspace(qbittorrent, hostDir).catch(() => undefined);
    }
  });

  test('rows sharing a download id reset and search every book once', async ({ api, mocks }) => {
    test.setTimeout(120_000);
    const suffix = Date.now().toString(36);
    const bookA = `book-a-${suffix}`;
    const bookB = `book-b-${suffix}`;
    const previousSeeker = await api.seeker.getConfig().then((res) => res.json());
    let instanceId: string | undefined;
    let clientId: string | undefined;
    let ruleId: string | undefined;
    let previousQueue: Record<string, unknown> | undefined;

    try {
      await setSearchEnabled(api, true);
      previousQueue = await pinQueueCleanerSchedule(api);
      const arranged = await arrangeMockInstance(api, `${suffix}-grouped`);
      instanceId = arranged.instanceId;
      clientId = arranged.clientId;

      const torrent = await addStalledTorrent(`grouped-${suffix}`, true);
      await stubLazyLibrarian(mocks, [
        historyRow(bookA, 'First Shared Book', torrent.infoHash),
        historyRow(bookB, 'Second Shared Book', torrent.infoHash),
        historyRow(bookA, 'First Shared Book', torrent.infoHash),
      ]);
      ruleId = await createStallRule(api);

      for (let run = 0; run < MIN_MAX_STRIKES; run++) {
        await runJob(token, 'QueueCleaner');
      }
      await expect
        .poll(() => torrentPresent(torrent.infoHash), {
          message: 'the stalled torrent was not removed',
          timeout: 30_000,
          intervals: [500],
        })
        .toBe(false);

      const calls = async (cmd: string) => apiCalls(await mocks.arr.findRequests({ method: 'GET', urlPath: '/api' }), cmd);

      await expect
        .poll(async () => (await calls('queueBook')).length, {
          message: 'both books were not reset',
          timeout: 30_000,
          intervals: [500],
        })
        .toBe(2);
      await expect
        .poll(async () => (await calls('searchBook')).length, {
          message: 'both books were not searched',
          timeout: 30_000,
          intervals: [500],
        })
        .toBe(2);

      const resetIds = (await calls('queueBook')).map((params) => params.get('id'));
      expect(resetIds.sort()).toEqual([bookA, bookB].sort());
      const searchIds = (await calls('searchBook')).map((params) => params.get('id'));
      expect(searchIds.sort()).toEqual([bookA, bookB].sort());
    } finally {
      if (ruleId) {
        await api.queueCleaner.deleteRule('stall', ruleId).catch(() => undefined);
      }
      await deleteClient(token, clientId);
      if (instanceId) {
        await api.arr.deleteInstance('lazylibrarian', instanceId).catch(() => undefined);
      }
      if (previousQueue) {
        await api.queueCleaner.updateConfig(previousQueue).catch(() => undefined);
      }
      await restoreSeeker(api, previousSeeker);
      await api.general.purgeStrikes().catch(() => undefined);
      await qbittorrent.clearAllTorrents().catch(() => undefined);
    }
  });

  test('dry run leaves the LazyLibrarian mock untouched and records a dry-run removal', async ({ api, mocks }) => {
    test.setTimeout(120_000);
    const suffix = Date.now().toString(36);
    const book = `book-dry-${suffix}`;
    const previousSeeker = await api.seeker.getConfig().then((res) => res.json());
    let instanceId: string | undefined;
    let clientId: string | undefined;
    let ruleId: string | undefined;
    let previousQueue: Record<string, unknown> | undefined;

    try {
      await setSearchEnabled(api, true);
      previousQueue = await pinQueueCleanerSchedule(api);
      await api.general.patch({ dryRun: true });
      const arranged = await arrangeMockInstance(api, `${suffix}-dry`);
      instanceId = arranged.instanceId;
      clientId = arranged.clientId;

      const torrent = await addStalledTorrent(`dry-${suffix}`, true);
      await stubLazyLibrarian(mocks, [historyRow(book, 'Dry Run Book', torrent.infoHash)]);
      ruleId = await createStallRule(api);

      for (let run = 0; run < MIN_MAX_STRIKES; run++) {
        await runJob(token, 'QueueCleaner');
      }

      await expect
        .poll(async () => (await eventsFor(api, 'QueueItemDeleted', torrent.infoHash)).filter((event) => event.isDryRun).length, {
          message: 'the dry-run removal was not recorded',
          timeout: 30_000,
          intervals: [500],
        })
        .toBeGreaterThan(0);

      // The purge waits for the removal to finish, so a late search is recorded by then.
      await api.general.patch({ dryRun: false });
      await expect
        .poll(async () => (await eventsFor(api, 'QueueItemDeleted', torrent.infoHash)).length, {
          message: 'the dry-run events were not purged',
          timeout: 60_000,
          intervals: [500],
        })
        .toBe(0);

      const requests = await mocks.arr.findRequests({ method: 'GET', urlPath: '/api' });
      expect(apiCalls(requests, 'getDownloadProgress'), 'dry run queried download progress').toEqual([]);
      expect(apiCalls(requests, 'queueBook'), 'dry run reset the book').toEqual([]);
      expect(apiCalls(requests, 'searchBook'), 'dry run searched the book').toEqual([]);
      expect(await torrentPresent(torrent.infoHash), 'dry run removed the torrent').toBe(true);
    } finally {
      await api.general.patch({ dryRun: false }).catch(() => undefined);
      if (ruleId) {
        await api.queueCleaner.deleteRule('stall', ruleId).catch(() => undefined);
      }
      await deleteClient(token, clientId);
      if (instanceId) {
        await api.arr.deleteInstance('lazylibrarian', instanceId).catch(() => undefined);
      }
      if (previousQueue) {
        await api.queueCleaner.updateConfig(previousQueue).catch(() => undefined);
      }
      await restoreSeeker(api, previousSeeker);
      await api.general.purgeStrikes().catch(() => undefined);
      await qbittorrent.clearAllTorrents().catch(() => undefined);
    }
  });

  test('does not search when the download stays in the client while the control is searched', async ({ api, mocks }) => {
    test.setTimeout(120_000);
    const suffix = Date.now().toString(36);
    const publicBook = `book-pub-${suffix}`;
    const privateBook = `book-priv-${suffix}`;
    const previousSeeker = await api.seeker.getConfig().then((res) => res.json());
    let instanceId: string | undefined;
    let clientId: string | undefined;
    const ruleIds: string[] = [];
    let previousQueue: Record<string, unknown> | undefined;

    try {
      await setSearchEnabled(api, true);
      previousQueue = await pinQueueCleanerSchedule(api);
      const arranged = await arrangeMockInstance(api, `${suffix}-stays`);
      instanceId = arranged.instanceId;
      clientId = arranged.clientId;

      const pub = await addStalledTorrent(`public-${suffix}`, false);
      const priv = await addStalledTorrent(`private-${suffix}`, true);
      await stubLazyLibrarian(mocks, [
        historyRow(publicBook, 'Public Book', pub.infoHash),
        historyRow(privateBook, 'Private Book', priv.infoHash),
      ]);
      ruleIds.push(await createStallRule(api, { privacyType: 'Public', deletePrivateTorrentsFromClient: false }));
      ruleIds.push(await createStallRule(api, { privacyType: 'Private', deletePrivateTorrentsFromClient: false }));

      for (let run = 0; run < MIN_MAX_STRIKES; run++) {
        await runJob(token, 'QueueCleaner');
      }

      await expect
        .poll(() => torrentPresent(pub.infoHash), {
          message: 'the public control torrent was not removed',
          timeout: 30_000,
          intervals: [500],
        })
        .toBe(false);
      expect(await torrentPresent(priv.infoHash), 'the private torrent was removed from the client').toBe(true);

      const calls = async (cmd: string) => apiCalls(await mocks.arr.findRequests({ method: 'GET', urlPath: '/api' }), cmd);

      await expect
        .poll(async () => (await calls('searchBook')).map((params) => params.get('id')), {
          message: 'the removed control never triggered its search',
          timeout: 30_000,
          intervals: [500],
        })
        .toContain(publicBook);

      expect(
        (await calls('searchBook')).filter((params) => params.get('id') === privateBook),
        'a search was triggered while the torrent stayed in the client',
      ).toEqual([]);
    } finally {
      for (const id of ruleIds) {
        await api.queueCleaner.deleteRule('stall', id).catch(() => undefined);
      }
      await deleteClient(token, clientId);
      if (instanceId) {
        await api.arr.deleteInstance('lazylibrarian', instanceId).catch(() => undefined);
      }
      if (previousQueue) {
        await api.queueCleaner.updateConfig(previousQueue).catch(() => undefined);
      }
      await restoreSeeker(api, previousSeeker);
      await api.general.purgeStrikes().catch(() => undefined);
      await qbittorrent.clearAllTorrents().catch(() => undefined);
    }
  });
});
