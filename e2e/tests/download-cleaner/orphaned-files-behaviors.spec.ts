import { test, expect } from '@playwright/test';
import { existsSync, readdirSync, statSync, utimesSync } from 'node:fs';
import { join, resolve } from 'node:path';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  updateDownloadCleanerConfig,
  getDownloadCleanerConfig,
  updateOrphanedFilesConfig,
  getGeneralConfig,
  updateGeneralConfig,
  triggerJob,
  OrphanedFilesConfigRequest,
} from '../helpers/app-api';
import { QBittorrentDriver } from '../helpers/torrent-clients/qbittorrent';
import { buildFolderTorrent, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared, writeFileShared } from '../helpers/shared-volume';
import { ORPHAN_FILES_VOLUME, takeAgedFile } from '../helpers/orphan-pool';
import { TEST_CONFIG } from '../helpers/test-config';

/**
 * Behavior-level coverage for the orphaned files cleaner that isn't
 * client-specific. The per-client integration matrix lives in
 * `orphaned-files-cleanup.spec.ts`; this file picks qBittorrent as the
 * single backing client and exercises configuration knobs:
 *
 *   - PurgeAfterHours (deletes aged, leaves recent, null = never purge)
 *   - MinFileAgeHours (skips fresh entries)
 *   - ExcludePatterns
 *   - Per-client config disabled = no-op
 *   - DryRun = read-only
 *
 * Move-path entries come from the orphan pool; the purge path backdates mtime. */

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const APP_DOWNLOADS = '/e2e-downloads';
const SLUG = 'qbittorrent-behaviors';
const HOST_SCAN_DIR = join(HOST_DOWNLOADS, SLUG);
const HOST_ORPHANED_DIR = join(HOST_DOWNLOADS, SLUG, 'orphaned');
const APP_SCAN_DIR = `${APP_DOWNLOADS}/${SLUG}`;
const APP_ORPHANED_DIR = `${APP_DOWNLOADS}/${SLUG}/orphaned`;

const CONTROL_SLUG = 'qbittorrent-behaviors-control';
const HOST_CONTROL_SCAN_DIR = join(HOST_DOWNLOADS, CONTROL_SLUG);
const HOST_CONTROL_ORPHANED_DIR = join(HOST_CONTROL_SCAN_DIR, 'orphaned');
const APP_CONTROL_SCAN_DIR = `${APP_DOWNLOADS}/${CONTROL_SLUG}`;
const APP_CONTROL_ORPHANED_DIR = `${APP_CONTROL_SCAN_DIR}/orphaned`;

// A decoy torrent parked outside the scan dir, so the client is never empty
// while these knobs are under test. It claims no test file.
const HOST_DECOY_PARENT = join(HOST_DOWNLOADS, 'qbittorrent');
const CLIENT_DECOY_PARENT = '/downloads';
const DECOY_NAME = '__cleanuparr_decoy__';

function backdateRecursive(path: string, hoursAgo: number): void {
  const t = (Date.now() - hoursAgo * 3600_000) / 1000;
  const visit = (p: string) => {
    utimesSync(p, t, t);
    if (statSync(p).isDirectory()) {
      for (const e of readdirSync(p)) visit(join(p, e));
    }
  };
  visit(path);
}

function writeOrphanFile(dir: string, name: string, content = 'orphan'): string {
  mkdirShared(dir);
  const path = join(dir, name);
  writeFileShared(path, content);
  return path;
}

async function waitForCondition(
  predicate: () => boolean | Promise<boolean>,
  timeoutMs: number,
  label: string,
): Promise<void> {
  const start = Date.now();
  while (Date.now() - start < timeoutMs) {
    if (await predicate()) {
      return;
    }
    await new Promise((r) => setTimeout(r, 500));
  }
  throw new Error(`Timed out after ${timeoutMs}ms waiting for: ${label}`);
}

async function triggerAndSettle(token: string): Promise<void> {
  const res = await triggerJob(token, 'DownloadCleaner');
  expect(res.ok, `triggerJob: ${res.status}`).toBe(true);
  // The cleaner is async on a worker thread. Give it time to walk the dirs.
  // No seeding downloads means no 10s arr-settle delay — a couple of seconds
  // is plenty in practice; polling still runs where it matters.
  await new Promise((r) => setTimeout(r, 3000));
}

interface OrphanEventRow {
  eventType?: string;
  itemTitle?: string;
  isDryRun?: boolean;
}

async function queryOrphanEvents(accessToken: string, eventType: string, search: string): Promise<OrphanEventRow[]> {
  const query = new URLSearchParams({ eventType, search, pageSize: '50' });
  const res = await fetch(`${TEST_CONFIG.appUrl}/api/events?${query}`, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
  if (!res.ok) {
    throw new Error(`events lookup failed: ${res.status} ${await res.text()}`);
  }
  const body = (await res.json()) as { items?: OrphanEventRow[] };
  return body.items ?? [];
}

async function waitForOrphanEvent(accessToken: string, eventType: string, search: string): Promise<void> {
  await expect
    .poll(async () => (await queryOrphanEvents(accessToken, eventType, search)).length, {
      message: `${eventType} event for ${search}`,
      timeout: 20_000,
      intervals: [500],
    })
    .toBeGreaterThanOrEqual(1);
}

test.describe.serial('Orphaned files cleanup — behaviors', () => {
  const driver = new QBittorrentDriver();
  let token: string;
  let clientId: string;
  const extraClientIds: string[] = [];

  test.beforeAll(async () => {
    token = await loginAndGetToken();

    // Clean slate: remove any leftover clients from other specs.
    const existing = await listDownloadClients(token);
    for (const client of existing) {
      await deleteDownloadClient(token, client.id);
    }

    // Enable the global download cleaner. Schedule is irrelevant since
    // the job is triggered manually.
    const dcCurrent = await (await getDownloadCleanerConfig(token)).json();
    await updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: dcCurrent.cronExpression || '0 0 * * * ?',
      useAdvancedScheduling: dcCurrent.useAdvancedScheduling ?? false,
      ignoredDownloads: [],
    });

    mkdirShared(HOST_DOWNLOADS);

    // Bring up qBittorrent and register it with Cleanuparr.
    await driver.ready();
    await driver.clearAllTorrents();

    // Seed the decoy torrent.
    // An empty client is covered by orphaned-files-empty-client.spec.ts.
    mkdirShared(HOST_DECOY_PARENT);
    const decoy = buildFolderTorrent(HOST_DECOY_PARENT, DECOY_NAME);
    await driver.addTorrent({
      metainfo: decoy.metainfo,
      savePath: CLIENT_DECOY_PARENT,
      name: DECOY_NAME,
      infoHash: decoy.infoHash,
    });
    await waitForCondition(
      async () => {
        const list = await driver.listTorrents();
        return list.some((t) => t.hash.toLowerCase() === decoy.infoHash.toLowerCase());
      },
      15_000,
      'decoy torrent registered in qBittorrent',
    );

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'qBittorrent behaviors',
      typeName: driver.typeName,
      host: driver.cleanuparrHost,
      username: driver.username ?? '',
      password: driver.password ?? '',
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: APP_SCAN_DIR,
    });
    expect(createRes.ok, `createDownloadClient: ${createRes.status}`).toBe(true);
    const created = await createRes.json();
    clientId = created.id;
  });

  test.beforeEach(async () => {
    // Reset filesystem state before each scenario.
    resetDirectory(HOST_SCAN_DIR);
    mkdirShared(HOST_ORPHANED_DIR);
    // The decoy stays registered between tests.
    // Its save path sits outside HOST_SCAN_DIR, so every entry here is unclaimed.
  });

  test.afterEach(async () => {
    for (const id of extraClientIds.splice(0)) {
      await deleteDownloadClient(token, id).catch(() => undefined);
    }
  });

  async function createControlClient(options: { minFileAgeHours?: number; purgeAfterHours?: number | null } = {}): Promise<void> {
    resetDirectory(HOST_CONTROL_SCAN_DIR);
    mkdirShared(HOST_CONTROL_ORPHANED_DIR);
    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: `qBittorrent behaviors control ${Date.now()}`,
      typeName: driver.typeName,
      host: driver.cleanuparrHost,
      username: driver.username ?? '',
      password: driver.password ?? '',
    });
    expect(createRes.ok, `createControlDownloadClient: ${createRes.status}`).toBe(true);
    const created = await createRes.json();
    extraClientIds.push(created.id);
    const configRes = await updateOrphanedFilesConfig(token, created.id, {
      enabled: true,
      scanDirectories: [APP_CONTROL_SCAN_DIR],
      orphanedDirectory: APP_CONTROL_ORPHANED_DIR,
      excludePatterns: [],
      minFileAgeHours: options.minFileAgeHours ?? 0,
      purgeAfterHours: options.purgeAfterHours ?? null,
    });
    expect(configRes.ok, `control updateOrphanedFilesConfig: ${configRes.status}`).toBe(true);
  }

  const configureOrphanedFiles = async (
    overrides: Partial<OrphanedFilesConfigRequest> = {},
  ): Promise<void> => {
    const config: OrphanedFilesConfigRequest = {
      enabled: true,
      scanDirectories: [APP_SCAN_DIR],
      orphanedDirectory: APP_ORPHANED_DIR,
      excludePatterns: [],
      minFileAgeHours: 0,
      purgeAfterHours: null,
      ...overrides,
    };
    const res = await updateOrphanedFilesConfig(token, clientId, config);
    expect(res.ok, `updateOrphanedFilesConfig: ${res.status}`).toBe(true);
  };

  test('PurgeAfterHours deletes aged entries from the orphaned directory', async () => {
    test.setTimeout(60_000);

    const aged = writeOrphanFile(HOST_ORPHANED_DIR, 'aged.bin');
    backdateRecursive(aged, 25);
    await configureOrphanedFiles({ purgeAfterHours: 24 });

    await triggerAndSettle(token);
    await waitForCondition(() => !existsSync(aged), 10_000, `purge of ${aged}`);
  });

  test('PurgeAfterHours leaves entries newer than the cutoff', async () => {
    test.setTimeout(60_000);

    const fresh = writeOrphanFile(HOST_ORPHANED_DIR, 'fresh.bin');
    const aged = writeOrphanFile(HOST_ORPHANED_DIR, 'aged-control.bin');
    backdateRecursive(aged, 25);
    await configureOrphanedFiles({ purgeAfterHours: 24 });

    await triggerAndSettle(token);
    await waitForCondition(() => !existsSync(aged), 10_000, `purge of ${aged}`);
    expect(existsSync(fresh)).toBe(true);
  });

  test('PurgeAfterHours null never purges, even very old entries', async () => {
    test.setTimeout(60_000);

    const ancient = writeOrphanFile(HOST_ORPHANED_DIR, 'ancient.bin');
    backdateRecursive(ancient, 24 * 365);
    await createControlClient({ purgeAfterHours: 24 });
    const agedControl = writeOrphanFile(HOST_CONTROL_ORPHANED_DIR, 'aged-control.bin');
    backdateRecursive(agedControl, 25);
    await configureOrphanedFiles({ purgeAfterHours: null });

    await triggerAndSettle(token);
    await waitForCondition(() => !existsSync(agedControl), 10_000, `purge of ${agedControl}`);
    expect(existsSync(ancient)).toBe(true);
  });

  test('MinFileAgeHours skips fresh entries in the scan directory', async () => {
    test.setTimeout(60_000);

    const fresh = takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_SCAN_DIR, 'too-fresh.bin'));
    const twoMinutesAgo = (Date.now() - 120_000) / 1000;
    utimesSync(fresh, twoMinutesAgo, twoMinutesAgo);
    await createControlClient({ minFileAgeHours: 0 });
    takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_CONTROL_SCAN_DIR, 'control-move.bin'));
    await configureOrphanedFiles({ minFileAgeHours: 1 });

    await triggerAndSettle(token);
    await waitForCondition(
      () => existsSync(join(HOST_CONTROL_ORPHANED_DIR, 'control-move.bin')),
      10_000,
      'control-move.bin to be moved',
    );
    // Still in the scan dir, not moved to orphaned dir.
    expect(existsSync(fresh)).toBe(true);
    expect(existsSync(join(HOST_ORPHANED_DIR, 'too-fresh.bin'))).toBe(false);
  });

  test('ExcludePatterns prevents matching entries from being moved', async () => {
    test.setTimeout(60_000);

    const excluded = takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_SCAN_DIR, 'metadata.nfo'), 'orphan');
    const matched = takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_SCAN_DIR, 'real-orphan.bin'), 'orphan');
    await configureOrphanedFiles({ excludePatterns: ['*.nfo'] });

    await triggerAndSettle(token);
    await waitForCondition(
      () => !existsSync(matched),
      10_000,
      'real-orphan.bin to be moved',
    );
    // .nfo file untouched.
    expect(existsSync(excluded)).toBe(true);
  });

  test('Disabled per-client config is a no-op', async () => {
    test.setTimeout(60_000);

    const orphan = takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_SCAN_DIR, 'leave-me.bin'), 'orphan');
    await createControlClient();
    takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_CONTROL_SCAN_DIR, 'control-move.bin'), 'orphan');
    await configureOrphanedFiles({ enabled: false });

    await triggerAndSettle(token);
    await waitForCondition(
      () => existsSync(join(HOST_CONTROL_ORPHANED_DIR, 'control-move.bin')),
      10_000,
      'control-move.bin to be moved',
    );
    expect(existsSync(orphan)).toBe(true);
    expect(existsSync(join(HOST_ORPHANED_DIR, 'leave-me.bin'))).toBe(false);
  });

  test.describe('DryRun', () => {
    test.afterEach(async () => {
      // Always clear dry-run so it doesn't leak into subsequent specs.
      const current = await getGeneralConfig(token);
      await updateGeneralConfig(token, { ...current, dryRun: false });
    });

    test('DryRun skips filesystem mutations', async () => {
      test.setTimeout(60_000);

      const name = `pretend-only-${Date.now().toString(36)}.bin`;
      const orphan = takeAgedFile(ORPHAN_FILES_VOLUME, join(HOST_SCAN_DIR, name), 'orphan');

      const current = await getGeneralConfig(token);
      await updateGeneralConfig(token, { ...current, dryRun: true });

      await configureOrphanedFiles();

      await triggerAndSettle(token);
      await waitForOrphanEvent(token, 'OrphanedFileMoved', name);
      expect(existsSync(orphan)).toBe(true);
      expect(existsSync(join(HOST_ORPHANED_DIR, name))).toBe(false);
    });

    test('DryRun keeps aged entries in the orphaned directory', async () => {
      test.setTimeout(60_000);

      const name = `aged-dry-run-${Date.now().toString(36)}.bin`;
      const aged = writeOrphanFile(HOST_ORPHANED_DIR, name);
      backdateRecursive(aged, 25);

      const current = await getGeneralConfig(token);
      await updateGeneralConfig(token, { ...current, dryRun: true });

      await configureOrphanedFiles({ purgeAfterHours: 24 });

      await triggerAndSettle(token);
      await waitForOrphanEvent(token, 'OrphanedFilePurged', name);
      expect(existsSync(aged)).toBe(true);
    });
  });
});
